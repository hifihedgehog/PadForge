using System;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Tests
{
    /// <summary>
    /// Remote Play between two PCs, from the request to its end: the talk,
    /// the stream that hangs on it, and the watching side's steps. Two linked
    /// PCs without sockets, on a clock the test turns.
    /// </summary>
    public class RemotePlayLinkTalkTests
    {
        private const long Ms = MediaClock.Millisecond, Second = MediaClock.Second;

        // ─────────────────────────────────────────────
        //  Two PCs
        // ─────────────────────────────────────────────

        /// <summary>What lies between them.</summary>
        private sealed class Wire
        {
            public readonly TurnedClock Clock = new();
            public readonly byte[] Key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
            public readonly Pc A, B;
            /// <summary>Loses a message of the talk. It gets the sender and the message.</summary>
            public Func<Pc, byte[], bool> LosesTalk = (_, _) => false;
            /// <summary>Loses a datagram of the stream.</summary>
            public Func<Pc, bool> LosesStream = _ => false;
            /// <summary>How long a message takes.</summary>
            public Func<double> Seconds = () => 0.005;
            public bool Doubles;
            /// <summary>Loses everything of the talk the first time it is sent, the answers too.</summary>
            public Wire LosesEachOnce()
            {
                var sent = new HashSet<string>();
                LosesTalk = (from, m) => sent.Add(from.Name + Convert.ToHexString(m));
                return this;
            }
            public readonly List<(double At, Pc From, byte[] Message)> Talk = new();
            /// <summary>The timers that run, and the talks each PC keeps.</summary>
            public (int, int, int) Left => (Clock.Timers, A.Kept, B.Kept);
            private readonly DateTimeOffset _start;

            public Wire()
            {
                _start = Clock.Now;
                A = new Pc(this, "a");
                B = new Pc(this, "b");
                (A.Other, B.Other) = (B, A);
                Connect();
            }

            public double Time => (Clock.Now - _start).TotalSeconds;
            public void Turn(double seconds) => Clock.Turn(seconds);

            /// <summary>A new connection, as after a drop.</summary>
            public void Connect()
            {
                RandomKey();
                foreach (var pc in new[] { A, B }) pc.Talks = new LinkTalks(pc, () => pc.Opened);
            }

            private void RandomKey() => new Random(Clock.Now.Millisecond).NextBytes(Key);

            public void Drop() { A.Talks.Close(); B.Talks.Close(); }

            public void Later(double seconds, Action call)
            {
                ITimer timer = null;
                timer = Clock.CreateTimer(_ => { timer?.Dispose(); call(); }, null, TimeSpan.FromSeconds(seconds), Timeout.InfiniteTimeSpan);
            }
        }

        private sealed class Pc(Wire wire, string name) : ILinkHost
        {
            private sealed record End(LinkCarrier Carrier, LinkPacket Received, bool Watching);

            private readonly End[] _streams = new End[256];
            private readonly bool[] _taken = new bool[256];
            public readonly string Name = name;
            public Pc Other;
            public LinkTalks Talks;
            public Action<LinkTalk> Opened;
            public int Offers;
            public readonly List<string> Log = new();

            public string PeerFingerprint => Other.Name;
            /// <summary>Runs when the key of a stream is taken, once.</summary>
            public Action KeyTaken;
            public byte[] DataKey { get { Interlocked.Exchange(ref KeyTaken, null)?.Invoke(); return [.. wire.Key]; } }
            public bool IsDirect { get; set; } = true;
            public long Now => wire.Clock.Now.Ticks;
            public TimeProvider Timers { get; set; } = wire.Clock;
            public int Taken => _taken.Count(t => t);
            public int Attached => _streams.Count(s => s != null);
            public int Kept => Count(Talks, "_talks");

            public void OnPool(Action call) => wire.Later(0, call);

            public void SendTalk(byte[] message)
            {
                Assert.False(Monitor.IsEntered(Talks.Gate));           // a send can wait, so nothing is locked around it
                wire.Talk.Add((wire.Time, this, message));
                if (wire.LosesTalk(this, message)) return;
                var to = Other.Talks;
                for (int i = wire.Doubles ? 2 : 1; i > 0; i--) wire.Later(wire.Seconds(), () => to.Receive(message));
            }

            public bool SendStream(ReadOnlySpan<byte> datagram)
            {
                if (!IsDirect || wire.LosesStream(this)) return false;
                byte[] d = datagram.ToArray();
                wire.Later(0.005, () =>
                {
                    if (Other._streams[d[1]] is { } end && end.Carrier.Open(d, out var packet)) end.Received(packet);
                });
                return true;
            }

            public void OfferPath() => Offers++;

            private int _next;

            public int TakeNumber()
            {
                for (int i = 0; i < 256; i++)
                {
                    int n = _next++ & 255;
                    if (_taken[n]) continue;
                    _taken[n] = true;
                    return n;
                }
                return -1;
            }

            public void Attach(int number, LinkCarrier carrier, LinkPacket received, bool watching)
            {
                Assert.True(_taken[number]);
                Assert.Null(_streams[number]);
                _streams[number] = new End(carrier, received, watching);
            }

            public void GiveBack(int number)
            {
                Assert.True(_taken[number]);
                _taken[number] = false;
                _streams[number] = null;
            }

            /// <summary>Takes every talk the other PC begins and notes what it says.</summary>
            public Pc Listens(Action<LinkTalk, string> on = null)
            {
                Opened = talk => Notes(talk, on);
                return this;
            }

            public LinkTalk Notes(LinkTalk talk, Action<LinkTalk, string> on = null)
            {
                talk.MessageArrived = json => { Log.Add(json); on?.Invoke(talk, json); };
                talk.Closed = why => Log.Add(why.ToString());
                return talk;
            }
        }

        private static int Count(object of, string field)
            => ((ICollection)of.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(of)).Count;

        private static bool IsMessage(byte[] m) => m[1] == 1;
        private static bool IsHeard(byte[] m) => m[1] == 2;
        private static bool IsGone(byte[] m) => m[1] == 3;
        private static bool IsPiece(byte[] m) => m[1] == 5;

        /// <summary>What a message has on the network, behind the seal and the headers of UDP and IPv6.</summary>
        private static int OnTheNetwork(byte[] m)
            => m.Length + PadForge.Engine.RemoteLink.LinkSession.HeaderSize + PadForge.Engine.RemoteLink.PeerCrypto.TagSize + 8 + 40;

        /// <summary>A text of so many characters that is the same nowhere, so a piece in a wrong place shows.</summary>
        private static string Text(int length, int seed)
        {
            var random = new Random(seed);
            return string.Create(length, random, (t, r) => { for (int i = 0; i < t.Length; i++) t[i] = (char)r.Next(32, 127); });
        }

        // ─────────────────────────────────────────────
        //  The talk
        // ─────────────────────────────────────────────

        [Fact]
        public void AMessage_IsLaidOutAsTheTwoPcsReadIt()
        {
            var wire = new Wire();
            wire.B.Listens();
            var talk = wire.A.Talks.Open();
            Assert.True(talk.Say("{\"type\":\"ask\"}"));
            wire.Turn(0.1);
            byte[] number = new byte[16];
            BinaryPrimitives.WriteUInt128BigEndian(number, talk.Number);
            Assert.Equal(2, wire.Talk.Count);
            Assert.Equal((wire.A, wire.B), (wire.Talk[0].From, wire.Talk[1].From));
            Assert.Equal([1, 1, .. number, 1, 0, 0, 0, .. "{\"type\":\"ask\"}"u8], wire.Talk[0].Message);
            Assert.Equal([1, 2, .. number, 1, 0, 0, 0], wire.Talk[1].Message);
            Assert.Equal(["{\"type\":\"ask\"}"], wire.B.Log);
            Assert.Equal(("b", "a"), (talk.PeerFingerprint, wire.B.PeerFingerprint));
            talk.End();
            wire.Turn(0.1);
            Assert.Equal(4, wire.Talk.Count);
            Assert.Equal([1, 3, .. number, 2, 0, 0, 0], wire.Talk[2].Message);
            Assert.Equal([1, 2, .. number, 2, 0, 0, 0], wire.Talk[3].Message);
            Assert.Equal(["{\"type\":\"ask\"}", "Lost"], wire.B.Log);
        }

        /// <summary>Messages and answers are lost, delayed, doubled and overtaken, and arrive once each and in order.</summary>
        [Theory]
        [InlineData(0.0, false)]
        [InlineData(0.15, false)]
        [InlineData(0.15, true)]
        [InlineData(0.6, true)]
        public void Messages_ArriveOnceAndInOrder(double loss, bool doubles)
        {
            for (int seed = 0; seed < 5; seed++)
            {
                var random = new Random(seed);
                var wire = new Wire { LosesTalk = (_, _) => random.NextDouble() < loss, Seconds = () => random.NextDouble() * 0.8, Doubles = doubles };
                LinkTalk back = null;
                wire.B.Listens();
                var opened = wire.B.Opened;
                wire.B.Opened = t => { back = t; opened(t); };
                var talk = wire.A.Notes(wire.A.Talks.Open());
                var heard = new List<int>();
                for (int i = 0; i < 30; i++) { int n = i; Assert.True(talk.Say("a" + n, () => heard.Add(n))); }
                for (int i = 0; i < 400 && back == null; i++) wire.Turn(0.1);
                for (int i = 0; i < 30; i++) Assert.True(back.Say("b" + i));
                wire.Turn(200);
                // With six of ten lost, a message can fail ten times. What came is still in order and without a hole.
                int came = wire.B.Log.Count(l => l[0] == 'a'), answered = wire.A.Log.Count(l => l[0] == 'b');
                if (loss < 0.5) Assert.Equal((30, 30), (came, answered));
                Assert.Equal(Enumerable.Range(0, came).Select(i => "a" + i), wire.B.Log.Where(l => l[0] == 'a'));
                Assert.Equal(Enumerable.Range(0, answered).Select(i => "b" + i), wire.A.Log.Where(l => l[0] == 'b'));
                Assert.Equal(Enumerable.Range(0, heard.Count), heard);
                Assert.InRange(heard.Count, came - 1, came);
            }
        }

        [Fact]
        public void ALostAnswer_IsGivenAgain()
        {
            var wire = new Wire();
            wire.B.Listens();
            int answers = 0, heard = 0;
            wire.LosesTalk = (_, m) => !IsMessage(m) && ++answers < 4;
            wire.A.Talks.Open().Say("x", () => heard++);
            wire.Turn(1.4);
            Assert.Equal((3, 0), (answers, heard));
            wire.Turn(0.2);
            Assert.Equal((4, 1), (answers, heard));
            Assert.Equal(["x"], wire.B.Log);                           // handled once
            wire.Turn(10);
            Assert.Equal(4, wire.Talk.Count(m => IsMessage(m.Message)));
            Assert.Equal(0, wire.Clock.Timers);
        }

        /// <summary>The streaming PC opens its half of a stream when "allowed" was heard. The watching PC's half has to be open by then.</summary>
        [Fact]
        public void HeardMeans_TheHandlerHasReturned()
        {
            var wire = new Wire();
            byte[] first = null;
            bool inside = false;
            wire.B.Listens((_, _) =>
            {
                Assert.DoesNotContain(wire.Talk, m => !IsMessage(m.Message));
                inside = true;
                wire.B.Talks.Receive(first);                           // it comes again while the handler works
                Assert.DoesNotContain(wire.Talk, m => !IsMessage(m.Message));
            });
            wire.A.Talks.Open().Say("x");
            first = wire.Talk[0].Message;
            wire.Turn(0.1);
            Assert.True(inside);
            Assert.Single(wire.Talk, m => !IsMessage(m.Message));
            wire.B.Talks.Receive(first);                               // and again later
            Assert.Equal(2, wire.Talk.Count(m => !IsMessage(m.Message)));
            Assert.Equal(["x"], wire.B.Log);
        }

        [Fact]
        public void AHandlerThatFails_DoesNotStopTheTalk()
        {
            var wire = new Wire();
            wire.B.Listens((_, json) => { if (json == "1") throw new InvalidOperationException(); });
            var talk = wire.A.Talks.Open();
            int heard = 0;
            for (int i = 1; i <= 3; i++) talk.Say(i.ToString(), () => { heard++; throw new InvalidOperationException(); });
            wire.Turn(1);
            Assert.Equal(["1", "2", "3"], wire.B.Log);
            Assert.Equal(3, heard);
        }

        /// <summary>The user of the other PC gets no answer for five seconds. Whether that PC still hears this one is not known here, so it is told for twenty more.</summary>
        [Fact]
        public void FiveSecondsWithoutAnAnswer_AreTheEnd()
        {
            var wire = new Wire { LosesTalk = (_, _) => true };
            var talk = wire.A.Notes(wire.A.Talks.Open());
            wire.Turn(100);                                            // a talk that says nothing waits for nothing
            Assert.True(talk.Say("x", () => wire.A.Log.Add("heard")));
            Assert.True(talk.Say("y"));
            wire.Turn(4.9);
            Assert.Empty(wire.A.Log);
            wire.Turn(0.2);
            Assert.Equal(["Lost"], wire.A.Log);
            Assert.False(talk.Say("z"));
            talk.End("bye");
            wire.Turn(30);
            Assert.Equal(["Lost"], wire.A.Log);
            Assert.Equal(Enumerable.Range(0, 10).Select(i => 100 + i * 0.5), wire.Talk.Where(m => IsMessage(m.Message)).Select(m => Math.Round(m.At, 3)));
            Assert.Equal(Enumerable.Range(0, 40).Select(i => 105 + i * 0.5), wire.Talk.Where(m => IsGone(m.Message)).Select(m => Math.Round(m.At, 3)));
            Assert.Equal(50, wire.Talk.Count);
            Assert.Equal((0, 0, 0), wire.Left);
        }

        [Fact]
        public void ADroppedConnection_EndsBothEnds()
        {
            var wire = new Wire();
            LinkTalk back = null;
            wire.B.Listens((t, _) => back = t);
            var talk = wire.A.Notes(wire.A.Talks.Open());
            talk.Say("x");
            wire.Turn(0.1);
            wire.LosesTalk = (_, _) => true;
            talk.Say("y");
            wire.Drop();
            wire.Turn(10);
            Assert.Equal(["Disconnected"], wire.A.Log);
            Assert.Equal(["x", "Disconnected"], wire.B.Log);
            Assert.False(talk.Say("z"));
            Assert.False(back.Say("z"));
            Assert.Null(wire.A.Talks.Open());
            wire.B.Talks.Receive(wire.Talk[0].Message);
            Assert.Equal(3, wire.Talk.Count);                          // x, its answer, y
            Assert.Equal(0, wire.Clock.Timers);
        }

        [Fact]
        public void TheLongestMessage_GoesThrough()
        {
            var wire = new Wire();
            wire.B.Listens();
            var talk = wire.A.Talks.Open();
            string longest = new string('x', 32 * 1024 - 2) + "\u00E4";                              // two bytes of UTF-8
            Assert.True(talk.Say(longest));
            Assert.False(talk.Say(longest + "y"));
            Assert.Throws<ArgumentException>(() => talk.End(longest + "y"));
            Assert.True(talk.Say("still open"));
            wire.Turn(0.1);
            Assert.Equal([longest, "still open"], wire.B.Log);
            Assert.Equal(28, wire.Talk.Count(m => IsPiece(m.Message)));

            // Longer ones do not come from a PadForge.
            var next = wire.A.Talks.Open();
            wire.B.Talks.Receive(LinkTalks.WriteMessage(next.Number, 1, new byte[32 * 1024 + 1]));
            wire.Turn(0.1);
            Assert.Equal(2, wire.B.Log.Count);
        }

        // ─────────────────────────────────────────────
        //  Long messages
        // ─────────────────────────────────────────────

        /// <summary>Many routers pass no part of a datagram on that the network has cut up. A browser's offer and its answer
        /// have several thousand bytes, and get through all the same.</summary>
        [Theory]
        [InlineData(1178)]                                             // the longest that one packet holds
        [InlineData(1179)]
        [InlineData(2352)]                                             // two full pieces
        [InlineData(2353)]
        [InlineData(6000)]
        [InlineData(32 * 1024)]
        public void ALongMessage_NeedsNoLargeDatagram(int length)
        {
            var wire = new Wire { LosesTalk = (_, m) => OnTheNetwork(m) > 1280 };
            string offer = Text(length, 1), answer = Text(length, 2);
            wire.B.Listens((talk, json) => { if (json == offer) talk.Say(answer); });
            var talk = wire.A.Notes(wire.A.Talks.Open());
            int heard = 0;
            Assert.True(talk.Say("ask"));
            Assert.True(talk.Say(offer, () => heard++));
            Assert.True(talk.Say("behind it"));
            wire.Turn(0.2);
            Assert.Equal(["ask", offer, "behind it"], wire.B.Log);
            Assert.Equal([answer], wire.A.Log);
            Assert.Equal(1, heard);
            Assert.InRange(wire.Talk.Max(m => OnTheNetwork(m.Message)), 1, 1280);
            Assert.Equal(length > 1178, wire.Talk.Any(m => IsPiece(m.Message)));
            // Each of the three was heard with one answer, and so was the one that came back.
            Assert.Equal((3, 1), (wire.Talk.Count(m => m.From == wire.B && IsHeard(m.Message)), wire.Talk.Count(m => m.From == wire.A && IsHeard(m.Message))));
        }

        [Fact]
        public void APiece_IsLaidOutAsTheTwoPcsReadIt()
        {
            var wire = new Wire();
            wire.B.Listens();
            string text = Text(2500, 3);
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            var talk = wire.A.Talks.Open();
            talk.Say(text);
            wire.Turn(0.1);
            byte[] number = new byte[16];
            BinaryPrimitives.WriteUInt128BigEndian(number, talk.Number);
            Assert.Equal(4, wire.Talk.Count);
            for (int i = 0; i < 3; i++)
                Assert.Equal([1, 5, .. number, 1, 0, 0, 0, (byte)i, 3, .. bytes.Skip(i * 1176).Take(1176)], wire.Talk[i].Message);
            Assert.Equal([1, 2, .. number, 1, 0, 0, 0], wire.Talk[3].Message);
            Assert.Equal([text], wire.B.Log);
        }

        /// <summary>The first message begins the talk, whichever of its pieces comes first.</summary>
        [Fact]
        public void PiecesInAnyOrder_AreOneMessage()
        {
            foreach (int first in Enumerable.Range(0, 6))
            {
                int sent = 0;
                var wire = new Wire();
                // Six pieces, and the one after another counts from the first on, round about.
                wire.Seconds = () => 0.01 * (1 + (sent++ + 6 - first) % 6);
                wire.B.Listens();
                string text = Text(6000, first);
                wire.A.Talks.Open().Say(text);
                wire.Turn(0.4);
                Assert.Equal([text], wire.B.Log);
            }
        }

        /// <summary>Only one piece gets through each time the message goes out. The ones that came are kept, so eight times are enough.</summary>
        [Fact]
        public void APieceThatCame_IsNotNeededAgain()
        {
            var wire = new Wire();
            wire.LosesTalk = (from, m) => IsPiece(m) && m[LinkTalks.Header] != (int)(wire.Time / 0.5);
            wire.B.Listens();
            string text = Text(8 * 1176, 4);
            bool heard = false;
            wire.A.Talks.Open().Say(text, () => heard = true);
            wire.Turn(3.4);
            Assert.Empty(wire.B.Log);
            wire.Turn(0.3);
            Assert.Equal([text], wire.B.Log);
            Assert.True(heard);
            wire.Turn(5);
            Assert.Equal(8 * 8, wire.Talk.Count(m => IsPiece(m.Message)));
        }

        /// <summary>Pieces and answers are lost, delayed, doubled and overtaken, beside short messages, and each message arrives whole,
        /// once and in order.</summary>
        [Theory]
        [InlineData(0.0, true)]
        [InlineData(0.2, false)]
        [InlineData(0.2, true)]
        public void LongMessages_ArriveOnceAndInOrder(double loss, bool doubles)
        {
            for (int seed = 0; seed < 8; seed++)
            {
                var random = new Random(seed);
                var wire = new Wire { LosesTalk = (_, _) => random.NextDouble() < loss, Seconds = () => random.NextDouble() * 0.8, Doubles = doubles };
                wire.B.Listens();
                var talk = wire.A.Notes(wire.A.Talks.Open());
                var said = Enumerable.Range(0, 20).Select(i => Text(random.Next(3) == 0 ? random.Next(1, 1178) : random.Next(1179, 32 * 1024 + 1), i)).ToList();
                foreach (string text in said) Assert.True(talk.Say(text));
                wire.Turn(120);
                Assert.Equal(said, wire.B.Log);
                Assert.Empty(wire.A.Log);
                talk.End();
                wire.Turn(30);
                Assert.Equal((0, 0, 0), wire.Left);
            }
        }

        /// <summary>The answer got lost. A message in pieces that comes again is answered once, and not for each of them.</summary>
        [Fact]
        public void ALostAnswerToALongMessage_IsGivenAgainOnce()
        {
            var wire = new Wire();
            wire.B.Listens();
            int answers = 0;
            bool heard = false;
            wire.LosesTalk = (_, m) => IsHeard(m) && ++answers < 3;
            string text = Text(20000, 5);
            wire.A.Talks.Open().Say(text, () => heard = true);
            wire.Turn(1.2);
            Assert.Equal((3, true), (answers, heard));
            Assert.Equal([text], wire.B.Log);
        }

        [Fact]
        public void PiecesThatMakeNoSense_AreDropped()
        {
            var wire = new Wire();
            wire.B.Listens();
            byte[] Piece(uint n, int i, int count, int size, byte with = (byte)'x')
            {
                byte[] m = [.. LinkTalks.WriteMessage(7, n, []), (byte)i, (byte)count, .. Enumerable.Repeat(with, size)];
                m[1] = 5;
                return m;
            }
            void Comes(params byte[][] pieces) { foreach (byte[] m in pieces) wire.B.Talks.Receive(m); wire.Turn(0.1); }
            Comes(Piece(1, 0, 0, 1), Piece(1, 0, 1, 10), Piece(1, 0, 29, 1176), Piece(1, 2, 2, 5), Piece(1, 0, 255, 1176));
            Comes(Piece(1, 0, 2, 1175), Piece(1, 0, 2, 1177), Piece(1, 1, 2, 1177), Piece(1, 1, 2, 0), Piece(0, 0, 2, 1176));
            Comes(Piece(1, 0, 2, 1176)[..23], Piece(1, 0, 2, 1176)[..22], Piece(2, 0, 2, 1176));       // the second message begins no talk
            Assert.Equal((0, 0), (wire.B.Kept, wire.Talk.Count));

            // As many as the longest message takes, and together longer than one may be.
            Comes([.. Enumerable.Range(0, 28).Select(i => Piece(1, i, 28, 1176))]);
            Assert.Empty(wire.B.Log);
            // The same message in other pieces: none of the old ones goes into it.
            Comes(Piece(1, 0, 3, 1176, (byte)'a'), Piece(1, 1, 3, 1176, (byte)'a'), Piece(1, 0, 2, 1176, (byte)'b'), Piece(1, 1, 2, 3, (byte)'b'));
            Assert.Equal([new string('b', 1179)], wire.B.Log);
            // A piece of a message that comes whole after it does not wait for the next one.
            Comes(Piece(2, 0, 2, 1176, (byte)'c'), LinkTalks.WriteMessage(7, 2, "whole"u8.ToArray()), Piece(3, 1, 2, 4, (byte)'d'));
            Comes(Piece(3, 1, 2, 4, (byte)'d'));
            Assert.Equal([new string('b', 1179), "whole"], wire.B.Log);
            Comes(Piece(3, 0, 2, 1176, (byte)'d'));
            Assert.Equal(new string('d', 1180), wire.B.Log[^1]);
        }

        /// <summary>The other PC goes away with a message on its way, the first one of the talk.</summary>
        [Fact]
        public void ATalkThatBeganWithAPiece_EndsLikeAnyOther()
        {
            var wire = new Wire { LosesTalk = (_, m) => IsPiece(m) && m[LinkTalks.Header] == 1 };
            wire.B.Listens();
            var talk = wire.A.Notes(wire.A.Talks.Open());
            talk.Say(Text(5000, 6));
            wire.Turn(5.2);
            Assert.Equal(["Lost"], wire.A.Log);
            Assert.Equal(["Lost"], wire.B.Log);
            Assert.Equal((0, 0, 0), wire.Left);

            wire.A.Notes(wire.A.Talks.Open()).Say(Text(5000, 6));
            wire.Turn(0.1);
            Assert.Equal(1, wire.B.Kept);
            wire.Drop();
            wire.Turn(0.1);
            Assert.Equal(["Lost", "Disconnected"], wire.B.Log);
            Assert.Equal((0, 0, 0), wire.Left);
        }

        [Fact]
        public void ThePartsOfATalk_AreCounted()
        {
            var wire = new Wire { LosesTalk = (_, _) => true };
            var talk = wire.A.Talks.Open();
            for (int i = 0; i < 1 + LinkTalk.MostWaiting; i++) Assert.True(talk.Say("x"));
            Assert.False(talk.Say("x"));

            // Sixteen talks, begun here or there.
            var talks = Enumerable.Range(0, 15).Select(_ => wire.A.Talks.Open()).ToList();
            Assert.DoesNotContain(null, talks);
            Assert.Null(wire.A.Talks.Open());
            wire.A.Listens();
            wire.A.Talks.Receive(LinkTalks.WriteMessage(5, 1, "x"u8.ToArray()));
            wire.Turn(0.1);
            Assert.Empty(wire.A.Log);
            talks[0].End();
            wire.A.Talks.Receive(LinkTalks.WriteMessage(5, 1, "x"u8.ToArray()));
            wire.Turn(0.1);
            Assert.Equal(["x"], wire.A.Log);
        }

        // ─────────────────────────────────────────────
        //  The end of a talk
        // ─────────────────────────────────────────────

        /// <summary>The page of a browser goes away, and the PC in between ends its talk. No stream falls silent here, so the end has to be said.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnEndWithoutAWord_ReachesTheOtherPc(bool losesEachOnce)
        {
            var wire = new Wire();
            LinkTalk back = null;
            wire.B.Listens((t, _) => back = t);
            var talk = wire.A.Notes(wire.A.Talks.Open());
            talk.Say("ask");
            wire.Turn(0.1);
            back.Say("allowed");
            wire.Turn(0.1);
            if (losesEachOnce) wire.LosesEachOnce();
            talk.End();
            wire.Turn(losesEachOnce ? 0.6 : 0.1);
            Assert.Equal(["ask", "Lost"], wire.B.Log);
            Assert.False(back.Say("news"));
            wire.Turn(60);
            Assert.Equal(["allowed", "Ended"], wire.A.Log);
            Assert.Equal(["ask", "Lost"], wire.B.Log);
            Assert.Equal(losesEachOnce ? 3 : 1, wire.Talk.Count(m => IsGone(m.Message)));            // lost, its answer lost, heard
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>Pages come and go on one connection. A talk that is over takes no place at either PC, and one whose end was not heard yet takes none either.</summary>
        [Theory]
        [InlineData(false, 0.1)]
        [InlineData(true, 3)]
        [InlineData(true, 0.05)]
        public void ManyTalks_FollowEachOther(bool losesEachOnce, double pause)
        {
            var wire = new Wire();
            var begun = new List<LinkTalk>();
            wire.B.Opened = t => { begun.Add(t); wire.B.Notes(t, (talk, _) => talk.Say("allowed")); };
            if (losesEachOnce) wire.LosesEachOnce();
            for (int i = 1; i <= 41; i++)
            {
                var talk = wire.A.Notes(wire.A.Talks.Open());
                Assert.True(talk.Say("ask " + i));
                wire.Turn(pause);
                talk.End();
            }
            wire.Turn(10);
            // Seldom does a request of 50 ms find all sixteen places taken. It comes again after half a second, and every one is heard.
            Assert.Equal(41, begun.Count);
            Assert.Equal(Enumerable.Range(1, 41).Select(i => "ask " + i).Order(), wire.B.Log.Where(l => l != "Lost").Order());
            Assert.Equal(41, wire.B.Log.Count(l => l == "Lost"));
            Assert.Equal(41, wire.A.Log.Count(l => l == "Ended"));
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>Both let go in the same moment. Each has its own end, once, and neither waits for the other.</summary>
        [Theory]
        [InlineData(null, null)]
        [InlineData("leave", null)]
        [InlineData(null, "ended")]
        [InlineData("leave", "ended")]
        public void BothEndAtOnce(string here, string there)
        {
            foreach (bool losesEachOnce in new[] { false, true })
            {
                var wire = new Wire();
                LinkTalk back = null;
                wire.B.Listens((t, _) => back = t);
                var talk = wire.A.Notes(wire.A.Talks.Open());
                talk.Say("ask");
                wire.Turn(0.1);
                if (losesEachOnce) wire.LosesEachOnce();
                talk.End(here);
                back.End(there);
                wire.Turn(losesEachOnce ? 3 : 0.1);
                Assert.Equal(["Ended"], wire.A.Log);
                Assert.Equal(["ask", "Ended"], wire.B.Log);
                Assert.Equal((0, 0, 0), wire.Left);
                int sent = wire.Talk.Count;
                wire.Turn(60);
                Assert.Equal(sent, wire.Talk.Count);
            }
        }

        /// <summary>The Stop button of the page says "leave" and closes its socket in the same moment.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WhatWasSaidBeforeTheEnd_StillArrives(bool losesEachOnce)
        {
            var wire = new Wire();
            if (losesEachOnce) wire.LosesEachOnce();
            wire.B.Listens();
            var talk = wire.A.Notes(wire.A.Talks.Open());
            foreach (string said in new[] { "ask", "view", "leave" }) Assert.True(talk.Say(said, () => wire.A.Log.Add("heard")));
            talk.End();
            Assert.False(talk.Say("late"));
            wire.Turn(5);
            Assert.Equal(["ask", "view", "leave", "Lost"], wire.B.Log);
            Assert.Equal(["Ended"], wire.A.Log);                       // and nobody is called about it any more
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>"leave" has to arrive, and the talk is over here before it has. The way is dead for 14 seconds, one less than drop a connection.</summary>
        [Fact]
        public void TheEnd_IsRepeatedUntilItWasHeard()
        {
            var wire = new Wire();
            LinkTalk back = null;
            wire.B.Listens((t, _) => back = t);
            var talk = wire.A.Notes(wire.A.Talks.Open(), (_, _) => Assert.Fail("nothing arrives after the end"));
            talk.Say("ask");
            wire.Turn(0.1);
            wire.LosesTalk = (_, _) => true;
            talk.Say("on its way", () => wire.A.Log.Add("heard"));
            talk.End("leave");
            talk.End("again");
            wire.Turn(12);
            Assert.Equal(["Ended"], wire.A.Log);
            Assert.True(back.Say("news"));                             // the other PC does not know yet
            wire.Turn(1.9);
            Assert.Equal(["ask"], wire.B.Log);
            wire.LosesTalk = (_, _) => false;
            wire.Turn(1);
            Assert.Equal(["ask", "on its way", "leave", "Lost"], wire.B.Log);
            Assert.False(back.Say("more news"));
            wire.Turn(30);
            Assert.Equal(["ask", "on its way", "leave", "Lost"], wire.B.Log);
            Assert.Equal(["Ended"], wire.A.Log);
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>A way that is full can lose a long message each time. The end is short and gets through.</summary>
        [Fact]
        public void AMessageThatNeverArrives_DoesNotHoldTheEnd()
        {
            var wire = new Wire { LosesTalk = (_, m) => IsPiece(m) };
            wire.B.Listens();
            var talk = wire.A.Notes(wire.A.Talks.Open());
            talk.Say("ask");
            wire.Turn(0.1);
            talk.Say(new string('x', 5000));
            talk.Say("behind it");                                     // it cannot come before the other one
            talk.End();
            wire.Turn(19);
            Assert.Equal(["ask"], wire.B.Log);
            wire.Turn(2);
            Assert.Equal(["ask", "Lost"], wire.B.Log);
            Assert.Equal((0, 0, 0), wire.Left);

            // Without an end it is a loss after five seconds, for both.
            wire.B.Log.Clear();
            talk = wire.A.Notes(wire.A.Talks.Open());
            talk.Say("ask");
            talk.Say(new string('x', 5000));
            wire.Turn(5.2);
            Assert.Equal(["ask", "Lost"], wire.B.Log);
            Assert.Equal(["Ended", "Lost"], wire.A.Log);
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>One way of the two is dead. The PC that hears nothing gives up, and the one that is not heard learns of it.</summary>
        [Fact]
        public void APcThatIsHeardButDoesNotHear_IsTold()
        {
            var wire = new Wire();
            LinkTalk back = null;
            wire.B.Listens((t, _) => back = t);
            var talk = wire.A.Notes(wire.A.Talks.Open());
            talk.Say("ask");
            wire.Turn(0.1);
            wire.LosesTalk = (from, _) => from == wire.A;
            back.Say("allowed");                                       // it arrives, and the answer does not
            wire.Turn(4.8);
            Assert.Equal(["allowed"], wire.A.Log);
            wire.Turn(0.3);
            Assert.Equal(["ask", "Lost"], wire.B.Log);
            Assert.Equal(["allowed", "Lost"], wire.A.Log);
            wire.Turn(30);
            Assert.Equal(["allowed", "Lost"], wire.A.Log);
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>Copies from a slow way arrive when it is over. No talk begins, and nobody is called.</summary>
        [Fact]
        public void ATalkThatIsOver_IsNotTakenUpAgain()
        {
            var wire = new Wire();
            wire.B.Listens((t, _) => t.Say("hello"));
            var talk = wire.A.Notes(wire.A.Talks.Open());
            talk.Say("x");
            wire.Turn(0.006);                                          // it has arrived, and the answer is on its way
            talk.End();
            wire.Turn(1);
            Assert.Equal(["Ended"], wire.A.Log);
            Assert.Equal(["x", "Lost"], wire.B.Log);
            int sent = wire.Talk.Count;
            foreach (var (_, from, m) in wire.Talk.ToArray()) from.Other.Talks.Receive(m);
            wire.B.Talks.Receive(LinkTalks.WriteMessage(talk.Number, 3, "behind the end"u8.ToArray()));
            wire.Turn(1);
            Assert.Equal(["Ended"], wire.A.Log);
            Assert.Equal(["x", "Lost"], wire.B.Log);
            Assert.All(wire.Talk.Skip(sent), m => Assert.True(IsHeard(m.Message)));                  // the end alone is answered
            Assert.Equal(sent + 1, wire.Talk.Count);

            // The end overtakes the only message there was. When that comes, it is too late.
            var late = wire.A.Talks.Open();
            wire.B.Talks.Receive(LinkTalks.WriteGone(late.Number, 2));
            Assert.Equal(LinkTalks.WriteGone(late.Number, 2)[2..], wire.Talk[^1].Message[2..]);
            Assert.True(IsHeard(wire.Talk[^1].Message));
            wire.B.Talks.Receive(LinkTalks.WriteMessage(late.Number, 1, "ask"u8.ToArray()));
            wire.Turn(1);
            Assert.Equal(["x", "Lost"], wire.B.Log);
            late.End();
            wire.Turn(1);
            Assert.Equal(sent + 2, wire.Talk.Count);                   // it had said nothing, so there is no end to say
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>The PC that was asked ends the talk without ever having said a word, in its handler or later.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ThePcThatWasAsked_MayEndWithoutAWord(bool inTheHandler)
        {
            var wire = new Wire();
            LinkTalk back = null;
            wire.B.Listens((t, _) => { back = t; if (inTheHandler) t.End(); });
            wire.A.Notes(wire.A.Talks.Open()).Say("ask");
            wire.Turn(1);
            back.End();
            wire.Turn(1);
            Assert.Equal(["Lost"], wire.A.Log);
            Assert.Equal(["ask", "Ended"], wire.B.Log);
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>Everything gets through but the end. After twenty seconds this PC forgets the talk, and what the other one says is not heard any more. So that one gives up too.</summary>
        [Fact]
        public void AnEndThatNeverArrives_IsNoticedByWhatIsNotHeard()
        {
            var wire = new Wire();
            LinkTalk back = null;
            wire.B.Listens((t, _) => back = t);
            var talk = wire.A.Notes(wire.A.Talks.Open());
            talk.Say("ask");
            wire.Turn(0.1);
            wire.LosesTalk = (from, m) => from == wire.A && IsGone(m);
            talk.End();
            wire.Turn(19);
            Assert.True(back.Say("heard while it is still said"));
            wire.Turn(5);
            Assert.Equal((0, 0, 1), wire.Left);
            Assert.True(back.Say("not heard"));
            wire.Turn(5.2);
            Assert.Equal(["ask", "Lost"], wire.B.Log);
            Assert.Equal(["Ended"], wire.A.Log);
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>A handler works while the end comes. It is over when that one has returned, and what it still says goes nowhere.</summary>
        [Fact]
        public void TheEndWaitsForTheHandler()
        {
            var wire = new Wire();
            LinkTalk talk = null;
            bool over = false;
            wire.B.Listens((t, json) =>
            {
                if (json != "work") return;
                for (int i = 0; i < 100; i++) wire.B.Talks.Receive(LinkTalks.WriteGone(talk.Number, 3));
                Assert.Equal(1, Count(t, "_calls"));                   // the other PC cannot make a pile of them
                wire.B.Talks.Receive(LinkTalks.WriteMessage(talk.Number, 3, "late"u8.ToArray()));
                Assert.False(t.Say("done"));
                Assert.Equal(["ask", "work"], wire.B.Log);
                if (over) t.End("mine");
            });
            foreach (bool endsItself in new[] { false, true })
            {
                over = endsItself;
                wire.B.Log.Clear();
                talk = wire.A.Notes(wire.A.Talks.Open());
                talk.Say("ask");
                talk.Say("work");
                wire.Turn(1);
                Assert.Equal(["ask", "work", endsItself ? "Ended" : "Lost"], wire.B.Log);
                Assert.DoesNotContain(wire.Talk, m => m.From == wire.B && !IsHeard(m.Message));
                talk.End();
                wire.Turn(1);
                Assert.Equal((0, 0, 0), wire.Left);
            }
        }

        /// <summary>The connection drops while the end is on its way. Nobody hears of it twice.</summary>
        [Fact]
        public void ADropAfterTheEnd_IsNoSecondEnd()
        {
            var wire = new Wire();
            wire.B.Listens();
            var talk = wire.A.Notes(wire.A.Talks.Open());
            talk.Say("ask");
            wire.Turn(0.1);
            wire.LosesTalk = (_, _) => true;
            talk.End();
            wire.Turn(1);
            wire.Drop();
            wire.Turn(30);
            Assert.Equal(["Ended"], wire.A.Log);
            Assert.Equal(["ask", "Disconnected"], wire.B.Log);
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>A way that is dead for long keeps what was not heard, and that has an end too.</summary>
        [Fact]
        public void EndsThatWait_AreCounted()
        {
            var wire = new Wire { LosesTalk = (_, _) => true };
            for (int i = 0; i < 64; i++)
            {
                var talk = wire.A.Talks.Open();
                talk.Say("ask");
                talk.End();
            }
            Assert.Null(wire.A.Talks.Open());
            wire.A.Listens();
            wire.A.Talks.Receive(LinkTalks.WriteMessage(5, 1, "x"u8.ToArray()));
            wire.Turn(0.1);
            Assert.Empty(wire.A.Log);
            wire.Turn(50);
            Assert.Equal((0, 0, 0), wire.Left);
            Assert.NotNull(wire.A.Talks.Open());
        }

        /// <summary>What another PC can make this one remember has an end: the last 64 talks. A message of an older one looks like the first of a new talk.</summary>
        [Fact]
        public void TheLastTalks_AreRemembered()
        {
            var wire = new Wire();
            int begun = 0;
            wire.B.Opened = talk => { begun++; talk.MessageArrived = _ => talk.End(); };
            for (int i = 0; i < 70; i++)
            {
                var talk = wire.A.Talks.Open();
                talk.Say("x");
                wire.Turn(0.1);
                talk.End();
            }
            Assert.Equal(70, begun);
            var said = wire.Talk.Where(t => t.From == wire.A && IsMessage(t.Message)).Select(t => t.Message).ToArray();
            Assert.Equal(70, said.Length);
            foreach (var late in said[6..]) wire.B.Talks.Receive(late);
            wire.Turn(1);
            Assert.Equal(70, begun);
            wire.B.Talks.Receive(said[5]);
            wire.Turn(1);
            Assert.Equal(71, begun);
            // The end of one talk, again and again, does not push the others out.
            for (int i = 0; i < 100; i++) wire.B.Talks.Receive(LinkTalks.WriteGone(7, 2));
            foreach (var late in said[8..]) wire.B.Talks.Receive(late);
            wire.Turn(1);
            Assert.Equal(71, begun);
        }

        /// <summary>The handler of "leave" is still at work when the end comes in on the network's thread. The program ends the talk there, and that is the end that counts.</summary>
        [Fact]
        public async Task AnEndBehindAMessage_WaitsUntilThatWasHandled()
        {
            Threaded a = new(), b = new();
            (a.Other, b.Other) = (b, a);
            using var works = new SemaphoreSlim(0);
            using var goesOn = new SemaphoreSlim(0);
            var ends = new List<LinkTalkEnd>();
            b.Opened = talk =>
            {
                talk.Closed = why => { lock (ends) ends.Add(why); };
                talk.MessageArrived = _ => { works.Release(); Assert.True(goesOn.Wait(5000)); talk.End(); };
            };
            var number = new UInt128(5, 0);
            b.Talks.Receive(LinkTalks.WriteMessage(number, 1, "leave"u8.ToArray()));
            Assert.True(await works.WaitAsync(5000));
            b.Talks.Receive(LinkTalks.WriteGone(number, 2));
            await Task.Delay(50);
            lock (ends) Assert.Empty(ends);
            goesOn.Release();
            Assert.True(SpinWait.SpinUntil(() => { lock (ends) return ends.Count > 0; }, 5000));
            await Task.Delay(50);
            Assert.Equal([LinkTalkEnd.Ended], ends);
        }

        [Fact]
        public void AHandlerMayEndTheTalk()
        {
            var wire = new Wire();
            wire.B.Listens((t, json) => { t.Say("one"); t.End("no"); t.Say("two"); });
            var talk = wire.A.Notes(wire.A.Talks.Open());
            talk.Say("x");
            talk.Say("y");
            wire.Turn(1);
            Assert.Equal(["x", "Ended"], wire.B.Log);
            Assert.Equal(["one", "no", "Lost"], wire.A.Log);
            Assert.Equal(0, wire.Clock.Timers);
        }

        [Fact]
        public void MessagesThatMakeNoSense_AreDropped()
        {
            var wire = new Wire();
            wire.A.Listens();
            byte[] good = LinkTalks.WriteMessage(9, 1, "x"u8.ToArray());
            void Bad(Action<byte[]> change) { byte[] b = [.. good]; change(b); wire.A.Talks.Receive(b); }
            Bad(b => b[0] = 2);
            Bad(b => b[1] = 0);
            Bad(b => b[1] = 4);
            Bad(b => b[18] = 0);                                       // number 0
            Bad(b => (b[1], b[18]) = (3, 0));
            Bad(b => b[18] = 2);                                       // it does not begin a talk
            Bad(b => b[21] = 1);
            Bad(b => b[1] = 2);                                        // the answer to nothing
            for (int length = 0; length < LinkTalks.Header; length++) wire.A.Talks.Receive(good[..length]);
            wire.Turn(1);
            Assert.Empty(wire.A.Log);
            Assert.Empty(wire.Talk);
            wire.A.Opened = null;                                      // Remote Play is not there
            wire.A.Talks.Receive(good);
            wire.Turn(1);
            Assert.Empty(wire.Talk);
            wire.A.Listens();
            wire.A.Talks.Receive(good[..LinkTalks.Header]);            // no text at all
            wire.Turn(1);
            Assert.Equal([""], wire.A.Log);
            // The third message is ahead of the second one. It waits for nobody here, and comes again.
            wire.A.Talks.Receive(LinkTalks.WriteMessage(9, 3, "third"u8.ToArray()));
            wire.Turn(1);
            Assert.Single(wire.Talk);
            foreach (uint n in new uint[] { 2, 3 })
            {
                wire.A.Talks.Receive(LinkTalks.WriteMessage(9, n, [(byte)('0' + n)]));
                wire.Turn(1);
            }
            Assert.Equal(["", "2", "3"], wire.A.Log);
        }

        /// <summary>Talks begun, used, ended and cut off from many threads at once. Each one is closed once, after everything else, and nothing hangs.</summary>
        [Fact]
        public async Task ManyThreads_LeaveNothingBehind()
        {
            var work = Task.Run(() => Parallel.For(0, 200, new ParallelOptions { MaxDegreeOfParallelism = 8 }, round =>
            {
                Threaded a = new(), b = new();
                (a.Other, b.Other) = (b, a);
                b.Opened = talk =>
                {
                    b.Watch(talk);
                    talk.MessageArrived = json => { b.Said(talk); talk.Say("back " + json); if (json == "7") talk.End("enough"); };
                };
                var talks = Enumerable.Range(0, 4).Select(_ => a.Watch(a.Talks.Open())).ToArray();
                Parallel.ForEach(talks, talk =>
                {
                    talk.MessageArrived = _ => a.Said(talk);
                    for (int i = 0; i < 10; i++) talk.Say(i.ToString(), () => a.Said(talk));
                    if (round % 3 == 0) talk.End(round % 2 == 0 ? "bye" : null);
                });
                if (round % 3 != 1) Thread.SpinWait(round * 50);
                LinkTalk[] begun = b.Watched;
                Parallel.Invoke(
                    () => { if (round % 4 != 0) { a.Talks.Close(); b.Talks.Close(); } },
                    () => { foreach (var talk in talks) talk.End(); },
                    () => { foreach (var talk in begun) talk.End(); });
                Assert.True(SpinWait.SpinUntil(() => a.AllClosed && b.AllClosed, 5000));
                Assert.Equal((0, 0), (a.Wrong, b.Wrong));
            }));
            await work.WaitAsync(TimeSpan.FromSeconds(60));
        }

        private sealed class Threaded : ILinkHost
        {
            private readonly Dictionary<LinkTalk, int> _closed = new();
            private int _wrong;
            public Threaded Other;
            public readonly LinkTalks Talks;
            public Action<LinkTalk> Opened;
            public Threaded() => Talks = new LinkTalks(this, () => Opened);
            public string PeerFingerprint => "";
            public byte[] DataKey => new byte[32];
            public bool IsDirect => true;
            public long Now => MediaClock.Now;
            public TimeProvider Timers => TimeProvider.System;
            public void OnPool(Action call) => ThreadPool.UnsafeQueueUserWorkItem(_ => call(), null);
            public void SendTalk(byte[] message) { if (message[2] % 5 != 0) Other.Talks.Receive(message); else OnPool(() => Other.Talks.Receive(message)); }
            public bool SendStream(ReadOnlySpan<byte> datagram) => false;
            public void OfferPath() { }
            public int TakeNumber() => -1;
            public void Attach(int number, LinkCarrier carrier, LinkPacket received, bool watching) { }
            public void GiveBack(int number) { }

            public LinkTalk Watch(LinkTalk talk)
            {
                lock (_closed) _closed.Add(talk, 0);
                talk.Closed = _ => { lock (_closed) if (++_closed[talk] != 1) _wrong++; };
                return talk;
            }

            public LinkTalk[] Watched { get { lock (_closed) return [.. _closed.Keys]; } }
            public void Said(LinkTalk talk) { lock (_closed) if (_closed[talk] != 0) _wrong++; }
            /// <summary>Second ends, and what came after an end. A talk catches what its handlers throw, so they are counted.</summary>
            public int Wrong { get { lock (_closed) return _wrong; } }
            public bool AllClosed { get { lock (_closed) return _closed.Values.All(c => c == 1); } }
        }

        // ─────────────────────────────────────────────
        //  The streaming PC's half
        // ─────────────────────────────────────────────

        /// <summary>A program that shows its screen, as far as the link sees it: it allows, starts when that was heard, and stops at the end.</summary>
        private sealed class Screen
        {
            private readonly Wire _wire;
            public readonly Pc Pc;
            /// <summary>What it says to a request in place of "allowed", or null.</summary>
            public Func<int, string> Instead = _ => null;
            public readonly List<JsonElement> Asks = new();
            public readonly List<string> Heard = new();
            public LinkTalk Talk;
            public LinkStream Stream;
            public MediaSender Sender;
            public int KeyFramesWanted, Running;
            public bool Still;
            /// <summary>Does nothing when it hears "leave".</summary>
            public bool Forgets;
            /// <summary>The most pictures a second it says it gives, or 0 for one that says nothing about it, as PadForge up to 7.1.1.</summary>
            public int MostRate;
            private bool _wantsKey;
            private int _spoken;

            public Screen(Wire wire, Pc pc)
            {
                _wire = wire;
                Pc = pc;
                pc.Opened = talk =>
                {
                    talk.MessageArrived = json =>
                    {
                        Heard.Add(json);
                        var m = JsonDocument.Parse(json).RootElement;
                        if (m.GetProperty("type").GetString() == "leave" && !Forgets) talk.End();
                        if (m.GetProperty("type").GetString() != "ask") return;
                        Talk = talk;
                        Asks.Add(m);
                        if (Instead(Asks.Count) is not { } said) Allow();
                        else if (said.Contains("ended")) talk.End(said);
                        else if (said != "") talk.Say(said);
                    };
                    talk.Closed = why => { Heard.Add(why.ToString()); if (talk == Talk) Sender = null; };
                };
            }

            public void Allow(string more = null)
            {
                var talk = Talk;
                var wish = LinkStreamWish.Read(Asks[^1]).Value;
                Stream = talk.OpenStream(wish.Slot);
                var sender = new MediaSender(Stream, Stream.Plan, new RateControl(10_000_000, 10_000_000)) { KeyFrameWanted = () => { KeyFramesWanted++; _wantsKey = true; }, Clock = () => Pc.Now };
                Stream.RtcpArrived = p => sender.OnRtcp(p);
                if (MostRate > 0) Stream.MostRate = MostRate;
                var terms = Stream.Terms;
                if (MostRate == 0) terms.Remove("rate");
                var allowed = new JsonObject { ["type"] = "allowed", ["pc"] = "Living Room", ["resume"] = "token " + Asks.Count, ["pad"] = null, ["displays"] = new JsonArray(1, 2), ["stream"] = terms };
                Assert.True(talk.Say(allowed.ToJsonString(), () => { Sender = sender; Running++; _wantsKey = true; Step(sender); }));
            }

            private void Step(MediaSender sender)
            {
                if (Sender != sender) { Running--; sender.Dispose(); return; }
                if (!Still)
                {
                    sender.SendVideo(Picture(_wantsKey), Pc.Now);
                    sender.SendAudio(new byte[] { 0xFC, (byte)_spoken++ }, Pc.Now);
                    _wantsKey = false;
                }
                sender.Pump(Pc.Now);
                _wire.Later(0.05, () => Step(sender));
            }

            private static byte[] Picture(bool key)
            {
                byte[] slice = [0, 0, 0, 1, key ? (byte)0x65 : (byte)0x41, .. Enumerable.Repeat((byte)7, 2500)];
                return key ? [0, 0, 0, 1, 0x67, 1, 2, 3, 0, 0, 0, 1, 0x68, 4, .. slice] : slice;
            }
        }

        /// <summary>Asks by hand, as the watching side does, and gives the talk back.</summary>
        private static LinkTalk AsksOnce(Wire wire, Pc pc, int slot)
        {
            var talk = pc.Notes(pc.Talks.Open());
            talk.Say($"{{\"type\":\"ask\",\"stream\":{{\"slot\":{slot},\"width\":800,\"height\":600}}}}");
            return talk;
        }

        [Fact]
        public void AStreamThatIsNeverHeard_EndsAfterFiveSeconds()
        {
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            AsksOnce(wire, wire.A, 7);
            wire.Turn(0.05);
            Assert.Equal((1, 1, 1), (screen.Running, wire.B.Taken, wire.B.Attached));
            wire.Turn(4.8);
            Assert.DoesNotContain("Lost", screen.Heard);
            wire.Turn(0.3);
            Assert.Equal("Lost", screen.Heard[^1]);
            wire.Turn(0.2);
            Assert.Equal((0, 0, 0), (screen.Running, wire.B.Taken, wire.B.Attached));
            Assert.Equal(2, wire.A.Log.Count);                         // "allowed", and the loss at once: the picture may arrive there without a sign of it here
            Assert.Equal("Lost", wire.A.Log[^1]);
        }

        /// <summary>The watching PC lets its request go without a word while the picture runs. The other PC stops at once and not when the silence is noticed.</summary>
        [Fact]
        public void AStream_EndsWithTheOtherEndOfItsTalk()
        {
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            var talk = AsksOnce(wire, wire.A, wire.A.TakeNumber());
            wire.Turn(0.5);
            Assert.Equal((1, 1, 1), (screen.Running, wire.B.Taken, wire.B.Attached));
            talk.End();
            wire.Turn(0.1);
            Assert.Equal((0, 0, 0), (screen.Running, wire.B.Taken, wire.B.Attached));
            Assert.Equal("Lost", screen.Heard[^1]);
        }

        /// <summary>"allowed" is on its way for as long as it takes. The five seconds begin with the first packet.</summary>
        [Fact]
        public void AStreamThatHasNotBegun_Waits()
        {
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            int lost = 0;
            wire.LosesTalk = (from, m) => from == wire.B && IsMessage(m) && ++lost < 9;
            AsksOnce(wire, wire.A, 7);
            wire.Turn(4.1);
            Assert.Equal(1, screen.Running);
            wire.Turn(4.5);
            Assert.Equal(1, screen.Running);
            wire.Turn(1);
            Assert.Equal(0, screen.Running);
        }

        [Fact]
        public void TwoSecondsOfSilence_EndAStreamThatRan()
        {
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            AsksOnce(wire, wire.A, wire.A.TakeNumber());
            wire.Turn(0.05);
            var terms = LinkTerms.Read(JsonDocument.Parse(wire.A.Log[0]).RootElement).Value;
            var carrier = new LinkCarrier(wire.Key, terms.KeySalt(screen.Talk.Number), false, (byte)terms.Slot, wire.A.SendStream);
            var report = new byte[8];
            RtcpWriter.ReceiverReport(report, 1);
            for (int i = 0; i < 60; i++) { carrier.Send(report); wire.Turn(0.2); }                  // twelve seconds
            Assert.Equal(1, screen.Running);
            carrier.Send([1, 2, 3]);                                   // anything that opens is a sign
            wire.Turn(1.9);
            Assert.Equal(1, screen.Running);
            wire.Turn(0.4);
            Assert.Equal(0, screen.Running);
            Assert.Equal("Lost", screen.Heard[^1]);
        }

        [Fact]
        public void OnlyReports_ReachTheSender()
        {
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            AsksOnce(wire, wire.A, wire.A.TakeNumber());
            wire.Turn(0.05);
            var got = new List<byte[]>();
            screen.Stream.RtcpArrived = got.Add;
            var terms = LinkTerms.Read(JsonDocument.Parse(wire.A.Log[0]).RootElement).Value;
            var carrier = new LinkCarrier(wire.Key, terms.KeySalt(screen.Talk.Number), false, (byte)terms.Slot, wire.A.SendStream);
            byte[] report = [0x80, 201, 0, 1, 0, 0, 0, 1];
            carrier.Send(report);
            carrier.Send(report.AsSpan(0, 7));                         // too short for one
            carrier.Send([0x80, 96, 0, 1, 0, 0, 0, 1]);                // the watching side sends no pictures
            carrier.Send([0x40, 201, 0, 1, 0, 0, 0, 1]);
            carrier.Send([1, 201, 0, 1, 0, 0, 0, 1]);
            carrier.Send([0x80, 0xFF, 0, 1, 0, 0, 0, 1]);              // type 127 of a picture with its marker
            carrier.Send(report);
            wire.Turn(0.1);
            Assert.Equal(new[] { report, report }, got);
        }

        [Fact]
        public void AStream_IsOneForEachTalk()
        {
            var wire = new Wire();
            LinkTalk back = null;
            wire.B.Listens((t, _) => back ??= t);
            var talk = wire.A.Talks.Open();
            talk.Say("x");
            wire.Turn(0.1);
            Assert.Null(back.OpenStream(-1));
            Assert.Null(back.OpenStream(256));
            var stream = back.OpenStream(255);
            Assert.NotNull(stream);
            Assert.Null(back.OpenStream(255));                         // the watching side takes one
            Assert.Equal((1, 1), (wire.B.Taken, wire.B.Attached));
            Assert.Equal(1200, stream.MaxPacket);
            Assert.NotSame(stream.Terms, stream.Terms);                // each can be put into a message
            Assert.Equal(stream.Terms.ToJsonString(), stream.Terms.ToJsonString());
            stream.Dispose();
            stream.Dispose();
            Assert.Equal((0, 0), (wire.B.Taken, wire.B.Attached));
            Assert.True(back.Say("the talk goes on"));
            Assert.Null(back.OpenStream(255));

            // The talk's end takes a stream along, and a talk that is over gives none.
            talk = wire.A.Talks.Open();
            back = null;
            talk.Say("x");
            wire.Turn(0.1);
            Assert.NotNull(back.OpenStream(3));
            back.End();
            Assert.Equal((0, 0), (wire.B.Taken, wire.B.Attached));
            Assert.Null(back.OpenStream(3));
            Assert.Equal(0, wire.B.Taken);
            for (int i = 0; i < 256; i++) wire.B.TakeNumber();
            back = null;
            wire.A.Talks.Open().Say("x");
            wire.Turn(0.1);
            Assert.Null(back.OpenStream(3));                           // every number is taken
        }

        // ─────────────────────────────────────────────
        //  The watching side
        // ─────────────────────────────────────────────

        /// <summary>A program that watches: it turns the watching side every 5 ms and notes what it hears.</summary>
        private sealed class Watcher
        {
            private readonly Wire _wire;
            public readonly Pc Pc;
            public readonly LinkWatch Watch;
            public bool Linked, Knows = true;
            public readonly List<(double At, LinkWatchState State)> States = new();
            public readonly List<string> Messages = new();
            public readonly List<(double At, bool Key)> Pictures = new();
            public readonly List<LinkSound> Sounds = new();

            public Watcher(Wire wire, Pc pc, bool linked = true)
            {
                Linked = linked;
                _wire = wire;
                Pc = pc;
                Watch = new LinkWatch((out LinkTalks talks) => { talks = Knows ? pc.Talks : null; return Linked; }, 1920, 1080, 60)
                {
                    Ask = () => new JsonObject { ["name"] = "Desk" },
                    StateChanged = s => { States.Add((wire.Time, s)); Assert.Equal(s, Watch.State); },
                    MessageArrived = Messages.Add,
                    SoundReady = Sounds.Add,
                };
                Watch.PictureReady = p => { using (p) Pictures.Add((wire.Time, p.IsKeyFrame)); };
                Step();
            }

            private void Step()
            {
                Watch.Tick(Pc.Now);
                _wire.Later(0.005, Step);
            }

            public LinkWatchState[] Names => States.Select(s => s.State).ToArray();
        }

        private static (Wire, Watcher, Screen) Both()
        {
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            return (wire, new Watcher(wire, wire.A), screen);
        }

        private static string Type(string json) => JsonDocument.Parse(json).RootElement.GetProperty("type").GetString();

        [Fact]
        public void AskAllowWatchAndLeave()
        {
            var (wire, watcher, screen) = Both();
            screen.Instead = _ => "{\"type\":\"waiting\",\"seconds\":60}";
            wire.Turn(30);                                             // the user takes his time
            Assert.Equal([LinkWatchState.Asking, LinkWatchState.Waiting], watcher.Names);
            var ask = Assert.Single(screen.Asks);
            Assert.Equal("Desk", ask.GetProperty("name").GetString());
            Assert.False(ask.TryGetProperty("resume", out _));
            Assert.Equal(new LinkStreamWish(ask.GetProperty("stream").GetProperty("slot").GetInt32(), 1920, 1080, 60) { SoundFrames = 4 }, LinkStreamWish.Read(ask));
            screen.Allow();
            wire.Turn(3);
            Assert.Equal([LinkWatchState.Asking, LinkWatchState.Waiting, LinkWatchState.Starting, LinkWatchState.Watching], watcher.Names);
            Assert.InRange(watcher.Pictures.Count, 58, 60);
            Assert.True(watcher.Pictures[0].Key);
            // The sound comes along, and each packet has the number after the last one's.
            Assert.InRange(watcher.Sounds.Count, 58, 60);
            Assert.Equal(Enumerable.Range(0, watcher.Sounds.Count), watcher.Sounds.Select(s => (int)s.Opus[1]));
            Assert.All(watcher.Sounds, s => Assert.Equal(s.Opus[1], (ushort)(s.Sequence - watcher.Sounds[0].Sequence)));
            // The program gets the message whole.
            Assert.Equal(["waiting", "allowed"], watcher.Messages.Select(Type));
            var allowed = JsonDocument.Parse(watcher.Messages[1]).RootElement;
            Assert.Equal(["type", "pc", "resume", "pad", "displays", "stream"], allowed.EnumerateObject().Select(p => p.Name));
            Assert.Equal(0, screen.KeyFramesWanted);
            Assert.InRange(watcher.Watch.Numbers.RoundTrip, 9 * Ms, 11 * Ms);
            Assert.True(watcher.Watch.Say("{\"type\":\"rest\",\"on\":true}"));

            watcher.Watch.Dispose();
            watcher.Watch.Dispose();
            wire.Turn(1);
            Assert.Equal(["ask", "rest", "leave"], screen.Heard[..3].Select(Type));
            Assert.Equal("Ended", Assert.Single(screen.Heard[3..]));
            Assert.Equal((0, 0), (wire.A.Taken, wire.A.Attached));
            Assert.False(watcher.Watch.Say("{}"));
            Assert.Equal((0, 0, 0), (screen.Running, wire.B.Taken, wire.B.Attached));
            Assert.Equal(4, watcher.States.Count);                     // no word after it was let go
        }

        /// <summary>The user of the other PC says yes after half a minute, and the program looks at the request while the stream is being
        /// opened. That request has its answer, so it is not made again.</summary>
        [Fact]
        public void AnAnswerAfterALongTime_IsNoLostRequest()
        {
            var (wire, watcher, screen) = Both();
            screen.Instead = _ => "{\"type\":\"waiting\",\"seconds\":60}";
            wire.Turn(30);
            bool looked = false;
            wire.A.KeyTaken = () => { watcher.Watch.Tick(wire.A.Now); looked = true; };
            screen.Allow();
            wire.Turn(3);
            Assert.True(looked);
            Assert.Single(screen.Asks);
            Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
            Assert.DoesNotContain(LinkWatchState.Interrupted, watcher.Names);
        }

        /// <summary>A no is a no. The reason is the other PC's word, whichever it is.</summary>
        [Theory]
        [InlineData("{\"type\":\"ended\",\"why\":\"refused\",\"seconds\":60}", "refused", 60)]
        [InlineData("{\"type\":\"ended\",\"why\":\"noScreen\"}", "noScreen", 0)]
        [InlineData("{\"type\":\"ended\",\"why\":\"tooSoon\",\"seconds\":12.5}", "tooSoon", 0)]
        [InlineData("{\"type\":\"ended\",\"why\":\"somethingNew\",\"seconds\":\"9\"}", "somethingNew", 0)]
        [InlineData("{\"type\":\"ended\",\"why\":7}", "failed", 0)]
        public void ANo_EndsIt(string said, string why, int seconds)
        {
            var (wire, watcher, screen) = Both();
            screen.Instead = _ => said;
            wire.Turn(300);
            Assert.Equal([LinkWatchState.Asking, LinkWatchState.Ended], watcher.Names);
            Assert.Equal((why, seconds), (watcher.Watch.Why, watcher.Watch.Seconds));
            Assert.Equal([said], watcher.Messages);
            Assert.Single(screen.Asks);
            Assert.Equal(0, wire.A.Taken);
            Assert.False(watcher.Watch.Say("{}"));
            watcher.Watch.NeedKeyFrame();
            watcher.Watch.Dispose();
        }

        [Fact]
        public void AnEndInTheMiddle_SaysWhy()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(2);
            screen.Talk.End("{\"type\":\"ended\",\"why\":\"stopped\"}");
            wire.Turn(5);
            Assert.Equal([LinkWatchState.Asking, LinkWatchState.Starting, LinkWatchState.Watching, LinkWatchState.Ended], watcher.Names);
            Assert.Equal("stopped", watcher.Watch.Why);
            Assert.Equal((0, 0, 0, 0), (wire.A.Taken, wire.A.Attached, wire.B.Taken, wire.B.Attached));
        }

        [Fact]
        public void APcThatIsNotLinkedOrTooOld_IsWaitedFor()
        {
            var wire = new Wire();
            _ = new Screen(wire, wire.B);
            var watcher = new Watcher(wire, wire.A, linked: false);
            wire.Turn(5);
            Assert.Empty(watcher.States);                              // it begins as this
            Assert.Equal(LinkWatchState.Unlinked, watcher.Watch.State);
            (watcher.Linked, watcher.Knows) = (true, false);
            wire.Turn(5);
            watcher.Knows = true;                                      // it was updated in the meantime
            wire.Turn(1);
            Assert.Equal([LinkWatchState.Unsupported, LinkWatchState.Asking, LinkWatchState.Starting, LinkWatchState.Watching], watcher.Names);
        }

        /// <summary>The picture never goes through a relay. A direct way is asked for, and waited for.</summary>
        [Fact]
        public void ARelay_IsNotEnough()
        {
            var wire = new Wire();
            wire.A.IsDirect = false;
            var screen = new Screen(wire, wire.B);
            var watcher = new Watcher(wire, wire.A);
            wire.Turn(20);
            Assert.Equal([LinkWatchState.Searching, LinkWatchState.NoPath], watcher.Names);
            Assert.InRange(watcher.States[1].At, 10, 10.2);
            Assert.Empty(screen.Asks);
            Assert.Equal(1, wire.A.Offers);
            wire.A.IsDirect = true;
            wire.Turn(1);
            Assert.Equal([LinkWatchState.Searching, LinkWatchState.NoPath, LinkWatchState.Asking, LinkWatchState.Starting, LinkWatchState.Watching], watcher.Names);
        }

        /// <summary>The other PC does not see a direct way yet. It is asked again every two seconds, and the user of this one sees a search.</summary>
        [Fact]
        public void Unreachable_IsNoEnd()
        {
            var (wire, watcher, screen) = Both();
            screen.Instead = n => n < 4 ? "{\"type\":\"ended\",\"why\":\"unreachable\"}" : null;
            wire.Turn(5.9);
            Assert.Equal(3, screen.Asks.Count);
            Assert.Equal(LinkWatchState.Searching, watcher.Watch.State);
            Assert.Null(watcher.Watch.Why);
            Assert.Equal(1, wire.A.Offers);
            wire.Turn(1);
            Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
            Assert.Equal([LinkWatchState.Asking, LinkWatchState.Searching, LinkWatchState.Starting, LinkWatchState.Watching], watcher.Names);
            Assert.Equal(1, wire.A.Taken);
        }

        /// <summary>The way breaks. After a second it says so, after two it asks again with the token, and the picture goes on.</summary>
        [Fact]
        public void ABrokenWay_IsPickedUpAgain()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(5);
            double broke = wire.Time;
            wire.LosesStream = _ => true;
            wire.LosesTalk = (_, _) => true;
            wire.Turn(12);
            Assert.Equal(LinkWatchState.Interrupted, watcher.Watch.State);
            Assert.InRange(watcher.States[^1].At - broke, 0.9, 1.1);
            Assert.Equal(0, screen.Running);                           // the streaming side gave up after two seconds
            Assert.Equal((0, 0), (wire.B.Taken, wire.B.Attached));
            wire.LosesStream = _ => false;
            wire.LosesTalk = (_, _) => false;
            wire.Turn(11);
            Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
            Assert.Equal(2, screen.Asks.Count);
            Assert.Equal("token 1", screen.Asks[1].GetProperty("resume").GetString());
            Assert.Equal((1, 1, 1, 1), (wire.A.Taken, wire.A.Attached, wire.B.Taken, wire.B.Attached));
            Assert.Equal(1, screen.Running);
        }

        /// <summary>This PC gives a request up while the other one still hears its reports. What was said into the broken way in between is void, and does not turn up later.</summary>
        [Fact]
        public void AWordIntoABrokenWay_IsNotSaidLater()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(2);
            wire.LosesStream = from => from == wire.B;
            wire.LosesTalk = (_, _) => true;
            Assert.True(watcher.Watch.Say("{\"type\":\"rest\",\"on\":true}"));
            wire.Turn(2.3);
            Assert.Equal(1, screen.Running);
            wire.LosesStream = _ => false;
            wire.LosesTalk = (_, _) => false;
            wire.Turn(5);
            Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
            Assert.Equal(["ask", "Lost", "ask"], screen.Heard.Select(h => h[0] == '{' ? Type(h) : h));
            Assert.Equal(1, screen.Running);
        }

        /// <summary>The direct way breaks and a relay carries the link on, so no request runs. The window closes now. The other PC hears that over the
        /// relay, with the token of the session it means, and nobody there is asked anything.</summary>
        [Fact]
        public void AnEndBetweenTwoRequests_ReachesTheOtherPc()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(5);
            wire.A.IsDirect = wire.B.IsDirect = false;
            wire.Turn(6);
            Assert.Equal((LinkWatchState.Searching, null, 0), (watcher.Watch.State, watcher.Watch.Input, wire.A.Taken));
            Assert.Equal("Lost", screen.Heard[^1]);
            int heard = screen.Heard.Count;
            watcher.Watch.Dispose();
            watcher.Watch.Dispose();
            wire.Turn(1);
            Assert.Equal(["""{"type":"leave","resume":"token 1"}""", "Ended"], screen.Heard.Skip(heard));
            Assert.Single(screen.Asks);
            Assert.Equal((0, 0), (wire.A.Kept, wire.B.Kept));
        }

        /// <summary>The window closes four seconds earlier, while the next request is on its way and nothing gets through. Once the relay carries
        /// the link, the other PC hears the end and not the request, which it could only refuse.</summary>
        [Fact]
        public void AnEndWhileItAsksAnew_ReachesTheOtherPc()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(5);
            wire.LosesStream = _ => true;
            wire.LosesTalk = (_, _) => true;
            wire.Turn(3);
            Assert.Equal((LinkWatchState.Interrupted, 1), (watcher.Watch.State, wire.A.Taken));
            watcher.Watch.Dispose();
            wire.Turn(3);
            wire.A.IsDirect = wire.B.IsDirect = false;
            wire.LosesTalk = (_, _) => false;
            wire.Turn(2);
            Assert.Equal(["ask", "Lost", "leave", "Ended"], screen.Heard.Select(h => h[0] == '{' ? Type(h) : h));
            Assert.Equal("token 1", JsonDocument.Parse(screen.Heard[2]).RootElement.GetProperty("resume").GetString());
            Assert.Equal((0, 0, 0), (wire.A.Taken, wire.A.Kept, wire.B.Kept));
        }

        /// <summary>A watch that nobody has answered, that is over, or whose PC is not linked has nothing to leave.</summary>
        [Theory]
        [InlineData("not asked")]
        [InlineData("ended")]
        [InlineData("unlinked")]
        [InlineData("old")]
        public void AnEndWithNothingToLeave_SaysNothing(string how)
        {
            var wire = new Wire();
            wire.A.IsDirect = how != "not asked";
            var screen = new Screen(wire, wire.B);
            var watcher = new Watcher(wire, wire.A);
            wire.Turn(5);
            if (how == "ended") screen.Talk.End("{\"type\":\"ended\",\"why\":\"stopped\"}");
            else if (how != "not asked") wire.A.IsDirect = wire.B.IsDirect = false;
            wire.Turn(6);
            (watcher.Linked, watcher.Knows) = (how != "unlinked", how != "old");
            int heard = screen.Heard.Count;
            watcher.Watch.Dispose();
            wire.Turn(1);
            Assert.Equal(heard, screen.Heard.Count);
        }

        /// <summary>A connection that drops takes the talk along at once. The new one is used as soon as it is there.</summary>
        [Fact]
        public void ANewConnection_IsUsedAtOnce()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(5);
            watcher.Linked = false;
            wire.Drop();
            wire.Turn(3);
            Assert.Equal(LinkWatchState.Unlinked, watcher.Watch.State);
            Assert.Equal((0, 0, 0, 0), (wire.A.Taken, wire.A.Attached, wire.B.Taken, wire.B.Attached));
            wire.Connect();
            watcher.Linked = true;
            double back = wire.Time;
            wire.Turn(1);
            Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
            Assert.InRange(watcher.Pictures.First(p => p.At > back).At - back, 0, 0.2);
            Assert.Equal("token 1", screen.Asks[1].GetProperty("resume").GetString());
        }

        /// <summary>The other PC keeps its permission for two minutes. Then it is over here as well.</summary>
        [Fact]
        public void TwoMinutesOfTrouble_AreTheEnd()
        {
            foreach (int how in new[] { 0, 1, 2 })
            {
                var (wire, watcher, screen) = Both();
                wire.Turn(5);
                if (how == 0) { watcher.Linked = false; wire.Drop(); }
                else if (how == 1) wire.LosesTalk = (_, _) => true;
                wire.LosesStream = _ => true;
                wire.Turn(118);
                Assert.NotEqual(LinkWatchState.Ended, watcher.Watch.State);
                wire.Turn(16);
                Assert.Equal((LinkWatchState.Ended, "lost"), (watcher.Watch.State, watcher.Watch.Why));
                wire.Turn(10);
                Assert.Equal((0, 0, 0, 0), (wire.A.Taken, wire.A.Attached, wire.B.Taken, wire.B.Attached));
                Assert.Equal(0, screen.Running);
            }
        }

        /// <summary>The way breaks for a minute, and three minutes later again. Each time has two minutes of its own.</summary>
        [Fact]
        public void EachTrouble_HasItsTwoMinutes()
        {
            var (wire, watcher, _) = Both();
            wire.Turn(5);
            for (int i = 0; i < 2; i++)
            {
                wire.LosesStream = _ => true;
                wire.Turn(60);
                Assert.NotEqual(LinkWatchState.Watching, watcher.Watch.State);
                wire.LosesStream = _ => false;
                wire.Turn(150);
                Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
            }
        }

        /// <summary>A request that nobody answers is made again, and leaves nothing behind.</summary>
        [Fact]
        public void ARequestWithoutAnAnswer_IsMadeAgain()
        {
            var (wire, watcher, screen) = Both();
            screen.Instead = n => n < 4 ? "" : null;
            wire.Turn(29);
            Assert.Equal(3, screen.Asks.Count);
            Assert.Equal([LinkWatchState.Asking], watcher.Names);
            Assert.Equal(1, wire.A.Taken);
            wire.Turn(3);
            Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
        }

        [Fact]
        public void AnAllowedStreamThatNobodyCanShow_IsGivenUp()
        {
            var (wire, watcher, screen) = Both();
            screen.Instead = _ => "{\"type\":\"allowed\",\"stream\":{\"slot\":1}}";
            wire.Turn(1);
            Assert.Equal((LinkWatchState.Ended, "failed"), (watcher.Watch.State, watcher.Watch.Why));
            Assert.Equal("leave", Type(screen.Heard[1]));
            Assert.Equal(0, wire.A.Taken);
        }

        /// <summary>The other PC says "allowed" again when a permission or a view changed. The stream that runs goes on.</summary>
        [Fact]
        public void AllowedTwice_IsOneStream()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(1);
            screen.Talk.Say("{\"type\":\"allowed\",\"resume\":\"newer\",\"pad\":\"p\"}");
            screen.Talk.Say("no JSON");
            screen.Talk.Say("[1]");
            wire.Turn(1);
            Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
            Assert.Equal((1, 1), (wire.A.Taken, screen.Running));
            Assert.Equal("no JSON", watcher.Messages[2]);              // the program decides about what this class does not know
            wire.LosesStream = _ => true;
            wire.Turn(3);
            wire.LosesStream = _ => false;
            wire.Turn(1);
            Assert.Equal("newer", screen.Asks[1].GetProperty("resume").GetString());
        }

        [Fact]
        public void ANewSize_IsSaidOnceItStandsStill()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(1);
            for (int i = 0; i < 20; i++) { watcher.Watch.Resize(1000 + i, 700, 60); wire.Turn(0.1); }
            Assert.Equal(["ask"], screen.Heard.Select(Type));
            wire.Turn(0.6);
            Assert.Equal(["ask", "view"], screen.Heard.Select(Type));
            var view = JsonDocument.Parse(screen.Heard[1]).RootElement;
            Assert.Equal(new LinkStreamWish(0, 1019, 700, 60) { SoundFrames = 4 }, LinkStreamWish.Read(view));
            wire.LosesStream = _ => true;
            wire.Turn(3);
            Assert.Equal(1019, LinkStreamWish.Read(screen.Asks[1]).Value.Width);
            wire.LosesStream = _ => false;
            watcher.Watch.Resize(0, 1_000_000, double.NaN);            // a window rolled up, or nonsense
            wire.Turn(8);
            Assert.Equal(new LinkStreamWish(0, 1, 16384, 0) { SoundFrames = 4 }, LinkStreamWish.Read(JsonDocument.Parse(screen.Heard.Last(h => h[0] == '{')).RootElement));
        }

        /// <summary>The window went to a display with another refresh rate and kept its size. The other PC hears of that as well, now and with a
        /// later request. A change that is none says nothing.</summary>
        [Fact]
        public void AnotherRefreshRate_IsSaidLikeANewSize()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(1);
            watcher.Watch.Resize(1920, 1080, 60);
            wire.Turn(1);
            Assert.Equal(["ask"], screen.Heard.Select(Type));
            watcher.Watch.Resize(1920, 1080, 144);
            wire.Turn(1);
            Assert.Equal(["ask", "view"], screen.Heard.Select(Type));
            Assert.Equal(new LinkStreamWish(0, 1920, 1080, 144) { SoundFrames = 4 }, LinkStreamWish.Read(JsonDocument.Parse(screen.Heard[1]).RootElement));
            wire.LosesStream = _ => true;
            wire.Turn(3);
            Assert.Equal(144, LinkStreamWish.Read(screen.Asks[1]).Value.Rate);
        }

        /// <summary>What the program decodes goes with each request and each "view", and with it that a decoder takes its size as it is, where that is so.
        /// A PC that decodes H.264 alone says nothing about it, as every PadForge before HEVC did.</summary>
        [Fact]
        public void TheCodecs_GoWithEachRequest()
        {
            LinkCodec hevc = new(PictureCodec.Hevc, 4096, 2176) { AsIs = true }, h264 = new(PictureCodec.H264, 1920, 1088) { Rate = 72, Bits = 50_000_000 };
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            var watcher = new Watcher(wire, wire.A, linked: false);
            Assert.Equal([new LinkCodec(PictureCodec.H264, 16384, 16384)], watcher.Watch.Codecs);
            watcher.Watch.Codecs = [hevc, h264];
            wire.Turn(1);
            watcher.Linked = true;
            wire.Turn(1);
            Assert.Equal(["ask"], screen.Heard.Select(Type));          // it was set before there was anybody to tell, so the request says it all
            Assert.Equal([hevc, h264], LinkStreamWish.Read(screen.Asks[0]).Value.Codecs);
            Assert.Equal(4, LinkStreamWish.Read(screen.Asks[0]).Value.SoundFrames);
            Assert.Equal(["codec width height asIs", "codec width height rate bits"], screen.Asks[0].GetProperty("stream").GetProperty("codecs").EnumerateArray()
                .Select(c => string.Join(' ', c.EnumerateObject().Select(p => p.Name))));
            watcher.Watch.Resize(800, 600, 60);
            wire.Turn(1);
            var view = LinkStreamWish.Read(JsonDocument.Parse(screen.Heard[1]).RootElement).Value;
            Assert.Equal((800, 600, 4), (view.Width, view.Height, view.SoundFrames));
            Assert.Equal([hevc, h264], view.Codecs);
            wire.LosesStream = _ => true;
            wire.Turn(3);
            Assert.Equal([hevc, h264], LinkStreamWish.Read(screen.Asks[1]).Value.Codecs);
        }

        /// <summary>The decoder for one codec failed. The other PC hears of what is left at once, also while a new size settles, and once. It hears as well
        /// when the next graphics card takes the same size turned.</summary>
        [Fact]
        public void OtherCodecs_AreSaidAtOnce()
        {
            LinkCodec hevc = new(PictureCodec.Hevc, 4096, 2176), h264 = new(PictureCodec.H264, 1920, 1088);
            var (wire, watcher, screen) = Both();
            watcher.Watch.Codecs = [hevc with { AsIs = true }, h264];
            wire.Turn(1);
            int before = screen.Heard.Count;
            watcher.Watch.Codecs = [hevc, h264];
            wire.Turn(1);
            Assert.Equal(++before, screen.Heard.Count);
            watcher.Watch.Codecs = [hevc, h264];                       // no news
            wire.Turn(1);
            Assert.Equal(before, screen.Heard.Count);
            watcher.Watch.Resize(1000, 700, 60);
            wire.Turn(0.1);
            watcher.Watch.Codecs = [hevc with { Hdr = true }, h264];
            wire.Turn(0.1);
            Assert.Equal(before + 1, screen.Heard.Count);
            var view = LinkStreamWish.Read(JsonDocument.Parse(screen.Heard[^1]).RootElement).Value;
            Assert.Equal(new LinkStreamWish(0, 1000, 700, 60) { Codecs = [hevc with { Hdr = true }, h264], SoundFrames = 4 }, view);
            Assert.Equal("h264", JsonDocument.Parse(screen.Heard[^1]).RootElement.GetProperty("stream").GetProperty("codecs").EnumerateArray()
                .Single(c => !c.TryGetProperty("hdr", out _)).GetProperty("codec").GetString());
            wire.Turn(2);
            Assert.Equal(before + 1, screen.Heard.Count);              // the size went along
            watcher.Watch.Codecs = null;
            wire.Turn(0.1);
            var stream = JsonDocument.Parse(screen.Heard[^1]).RootElement.GetProperty("stream");
            Assert.Equal(["width", "height", "rate", "soundFrames"], stream.EnumerateObject().Select(p => p.Name));
            Assert.Equal(before + 2, screen.Heard.Count);
        }

        /// <summary>How many channels the sound output plays goes along with the request. Another output is said at once, and once. Stereo needs no
        /// word.</summary>
        [Fact]
        public void TheChannelsOfAnotherOutput_AreSaidAtOnce()
        {
            var wire = new Wire();
            var (screen, watcher) = (new Screen(wire, wire.B), new Watcher(wire, wire.A, linked: false));
            Assert.Equal(2, watcher.Watch.Channels);
            watcher.Watch.Channels = 8;
            watcher.Linked = true;
            wire.Turn(3);
            Assert.Equal(["ask"], screen.Heard.Select(Type));
            Assert.Equal(8, LinkStreamWish.Read(screen.Asks[0]).Value.Channels);
            foreach (var (set, said) in new[] { (7, 6), (6, 0), (2, 2), (0, 0), (8, 8) })
            {
                int before = screen.Heard.Count;
                watcher.Watch.Channels = set;
                wire.Turn(0.1);
                Assert.Equal(before + (said == 0 ? 0 : 1), screen.Heard.Count);
                if (said == 0) continue;
                var view = JsonDocument.Parse(screen.Heard[^1]).RootElement;
                Assert.Equal(said, LinkStreamWish.Read(view).Value.Channels);
                Assert.Equal(said != 2, view.GetProperty("stream").TryGetProperty("channels", out _));
            }
        }

        /// <summary>How many pictures a second the other PC gives comes with each stream it allows. A PC that does not say gives 120.</summary>
        [Fact]
        public void TheMostPicturesOfThePc_ComeWithTheStream()
        {
            var (wire, watcher, screen) = Both();
            screen.MostRate = 240;
            Assert.Equal(0, watcher.Watch.MostRate);
            wire.Turn(1);
            Assert.Equal(240, watcher.Watch.MostRate);
            wire.LosesStream = _ => true;
            wire.Turn(1.5);
            Assert.Equal(LinkWatchState.Interrupted, watcher.Watch.State);
            Assert.Equal(240, watcher.Watch.MostRate);                 // nothing else is known yet
            screen.MostRate = 0;
            wire.Turn(1.5);
            Assert.Equal(2, screen.Asks.Count);
            Assert.Equal(120, watcher.Watch.MostRate);
        }

        /// <summary>A list no reader would take is put right where it is set: sizes within what a message may say, no number below zero, and each codec once.</summary>
        [Fact]
        public void ImpossibleCodecs_ArePutRight()
        {
            using var watch = new LinkWatch(() => null, "aa", 800, 600, 60);
            watch.Codecs = [new(PictureCodec.Hevc, 0, 100_000), new(PictureCodec.Hevc, 5, 5), new(PictureCodec.H264, 640, -1) { Rate = -1, Bits = -1 }];
            Assert.Equal([new LinkCodec(PictureCodec.Hevc, 1, 16384), new LinkCodec(PictureCodec.H264, 640, 1)], watch.Codecs);
            watch.Codecs = [];
            Assert.Equal([new LinkCodec(PictureCodec.H264, 16384, 16384)], watch.Codecs);
        }

        /// <summary>The window changed its size before there was anybody to tell. The request has the new one.</summary>
        [Fact]
        public void ANewSizeBeforeTheRequest_IsInIt()
        {
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            var watcher = new Watcher(wire, wire.A, linked: false);
            watcher.Watch.Resize(640, 480, 60);
            wire.Turn(2);
            watcher.Linked = true;
            wire.Turn(2);
            Assert.Equal(["ask"], screen.Heard.Select(Type));
            var wish = LinkStreamWish.Read(screen.Asks[0]).Value;
            Assert.Equal((640, 480), (wish.Width, wish.Height));
        }

        /// <summary>No number for a stream is free, or too many talks run. Nothing is asked and nothing is kept, and it goes on when there is room.</summary>
        [Fact]
        public void WithoutRoom_ItWaits()
        {
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            for (int i = 0; i < 256; i++) Assert.Equal(i, wire.A.TakeNumber());
            var watcher = new Watcher(wire, wire.A);
            wire.Turn(5);
            Assert.Equal([LinkWatchState.Asking], watcher.Names);
            for (int i = 0; i < 256; i++) wire.A.GiveBack(i);
            var others = Enumerable.Range(0, 16).Select(_ => wire.A.Talks.Open()).ToArray();
            Assert.Null(wire.A.Talks.Open());
            wire.Turn(5);
            Assert.Empty(screen.Asks);
            Assert.Equal(0, wire.A.Taken);
            others[3].End();
            wire.Turn(1);
            Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
        }

        /// <summary>The program lets go, or the connection drops, just while the program writes its part of the request.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnEndWhileItAsks_LeavesNothingBehind(bool letsGo)
        {
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            var watcher = new Watcher(wire, wire.A, linked: false);
            int asked = 0;
            watcher.Watch.Ask = () =>
            {
                asked++;
                if (letsGo) watcher.Watch.Dispose();
                else wire.Drop();
                return new JsonObject();
            };
            watcher.Linked = true;
            wire.Turn(1);
            Assert.InRange(asked, 1, 10);
            Assert.Empty(screen.Heard);
            Assert.Empty(wire.Talk);
            Assert.Equal((0, 0), (wire.A.Taken, wire.A.Attached));
        }

        /// <summary>The connection drops when the talk is open and the request is not said yet. The next look finds that out, and it
        /// asks again over the next connection.</summary>
        [Fact]
        public async Task ADropJustBeforeItAsks_IsNoticedAtOnce()
        {
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            var watcher = new Watcher(wire, wire.A, linked: false);
            object gate = typeof(LinkWatch).GetField("_gate", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(watcher.Watch);
            Task drops = null;
            watcher.Watch.Ask = () =>
            {
                // Holds what the request is written under, until the talk is open.
                var held = new ManualResetEventSlim();
                drops ??= Task.Run(() =>
                {
                    lock (gate)
                    {
                        held.Set();
                        var talks = (IDictionary)typeof(LinkTalks).GetField("_talks", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(wire.A.Talks);
                        Assert.True(SpinWait.SpinUntil(() => { lock (wire.A.Talks.Gate) return talks.Values.Cast<LinkTalk>().Any(t => t.Closed != null); }, 30_000));
                        wire.Drop();
                        wire.Turn(0);                                  // the talk says that it is closed
                    }
                });
                if (screen.Asks.Count == 0 && !drops.IsCompleted) held.Wait();
                return new JsonObject();
            };
            watcher.Linked = true;
            wire.Turn(0.2);                                            // its next look
            await drops;
            watcher.Linked = false;
            wire.Turn(0.5);
            Assert.Equal(LinkWatchState.Unlinked, watcher.Watch.State);
            wire.Connect();
            watcher.Linked = true;
            wire.Turn(3);
            Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
            Assert.Equal((1, 1), (wire.A.Taken, wire.A.Attached));
        }

        /// <summary>A program that wants the state alone gives no handlers.</summary>
        [Fact]
        public void WithoutHandlers_ItWatches()
        {
            var wire = new Wire();
            var screen = new Screen(wire, wire.B);
            using var watch = new LinkWatch((out LinkTalks talks) => { talks = wire.A.Talks; return true; }, 800, 600, double.NaN);
            Assert.Equal(new LinkWatchNumbers(-1, 0, 0, 0, 0, 0, 0), watch.Numbers);
            Assert.Equal((null, 0), (watch.Why, watch.Seconds));
            watch.NeedKeyFrame();
            for (int i = 0; i < 400; i++) { watch.Tick(wire.A.Now); wire.Turn(0.005); }
            Assert.Equal(LinkWatchState.Watching, watch.State);
            Assert.InRange(watch.Numbers.Pictures, 35, 40);
            Assert.Equal(new LinkStreamWish(LinkStreamWish.Read(screen.Asks[0]).Value.Slot, 800, 600, 0) { SoundFrames = 4 }, LinkStreamWish.Read(screen.Asks[0]));
        }

        /// <summary>No link server runs yet.</summary>
        [Fact]
        public void WithoutALink_ItWaits()
        {
            using var watch = new LinkWatch(() => null, "aa", 800, 600, 60);
            for (int i = 0; i < 100; i++) watch.Tick(MediaClock.Now + i * Second);
            Assert.Equal(LinkWatchState.Unlinked, watch.State);
        }

        /// <summary>The user of the other PC says yes just when nothing gets through. That PC gives up after five seconds, and says so
        /// when it can. The question has no limit here, so without that word this one would wait on until the connection is gone.</summary>
        [Fact]
        public void AnAnswerThatNeverArrives_IsAskedForAgain()
        {
            var (wire, watcher, screen) = Both();
            screen.Instead = n => n == 1 ? "{\"type\":\"waiting\",\"seconds\":60}" : null;
            wire.Turn(5);
            wire.LosesTalk = (_, _) => true;
            screen.Allow();
            wire.Turn(10);
            Assert.Equal("Lost", screen.Heard[^1]);
            Assert.Equal(0, wire.B.Taken);
            Assert.Equal(LinkWatchState.Waiting, watcher.Watch.State);
            wire.LosesTalk = (_, _) => false;
            wire.Turn(3);
            Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
            Assert.Equal(2, screen.Asks.Count);
        }

        /// <summary>The other program does nothing with "leave", or fails over it. Its side of the talk is over all the same.</summary>
        [Fact]
        public void LeaveIsTheEnd_WhateverTheProgramDoes()
        {
            var (wire, watcher, screen) = Both();
            screen.Forgets = true;
            wire.Turn(2);
            watcher.Watch.Dispose();
            wire.Turn(0.1);
            Assert.Equal(["ask", "leave"], screen.Heard[..2].Select(Type));
            Assert.Equal("Lost", Assert.Single(screen.Heard[2..]));
            Assert.Equal((0, 0, 0), (screen.Running, wire.B.Taken, wire.B.Attached));
        }

        /// <summary>Letting go while the request is still on its way.</summary>
        [Fact]
        public void LeavingEarly_StopsTheQuestion()
        {
            var (wire, watcher, screen) = Both();
            screen.Instead = _ => "{\"type\":\"waiting\"}";
            wire.Turn(0.002);
            watcher.Watch.Dispose();
            wire.Turn(1);
            Assert.Equal(["ask", "leave"], screen.Heard[..2].Select(Type));
            Assert.Equal("Ended", Assert.Single(screen.Heard[2..]));
            Assert.Empty(watcher.Messages);
            Assert.Equal(0, wire.A.Taken);
        }

        /// <summary>A still screen sends reports and nothing else, and that is no fault.</summary>
        [Fact]
        public void AStillScreen_IsStillWatched()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(2);
            screen.Still = true;
            wire.Turn(60);
            Assert.Equal([LinkWatchState.Asking, LinkWatchState.Starting, LinkWatchState.Watching], watcher.Names);
            Assert.Equal(1, screen.Running);
        }

        // ─────────────────────────────────────────────
        //  The keyboard and mouse beside the picture
        // ─────────────────────────────────────────────

        /// <summary>A program that notes what the other PC's touch, mouse and keyboard do.</summary>
        private sealed class Typed : IPlayInputOutput
        {
            public readonly List<string> Said = new();
            public void Move(int x, int y) => Said.Add(x + "," + y);
            public void Point(int x, int y) => Said.Add("@" + x + "," + y);
            public void Apply(in PlayInputEvent input) => Said.Add(input.Kind + " " + (char)input.Code);
            public void Touch(ReadOnlySpan<PlayTouch> touches)
            {
                foreach (var (finger, phase, x, y) in touches) Said.Add(finger + " " + phase + " " + x + "," + y);
            }
        }

        private static PlayInputEvent Key(char key, bool down) => new(down ? PlayInputKind.KeyDown : PlayInputKind.KeyUp, false, key, 0x11);

        [Fact]
        public void KeysAndMotion_ComeOutOnTheOtherPc()
        {
            var (wire, watcher, screen) = Both();
            screen.Instead = _ => "{\"type\":\"waiting\"}";
            wire.Turn(0.5);
            Assert.Null(watcher.Watch.Input);                          // no stream, no way
            screen.Allow();
            wire.Turn(0.5);
            var typed = new Typed();
            var input = watcher.Watch.Input;
            Assert.Same(input, watcher.Watch.Input);
            Assert.True(input.Event(Key('A', true), 100, 100, wire.A.Now));
            Assert.True(input.Event(Key('A', false), 100, 100, wire.A.Now));
            wire.Turn(0.1);
            Assert.Null(screen.Stream.Input);
            screen.Stream.Input = typed;                               // its user allows it now
            wire.Turn(0.1);
            Assert.Empty(typed.Said);                                  // and what was typed before is gone
            for (int i = 1; i <= 200; i++)                             // more than may be on their way at once
            {
                Assert.True(input.Event(Key('W', i % 2 == 1), 100 + i, 100, wire.A.Now), i.ToString());
                wire.Turn(0.01);
            }
            Assert.Equal(Enumerable.Range(1, 200).SelectMany(i => new[] { "1,0", i % 2 == 1 ? "KeyDown W" : "KeyUp W" }), typed.Said);
            input.Motion(290, 105, wire.A.Now);
            wire.Turn(0.1);
            Assert.Equal("-10,5", typed.Said[^1]);
            // Neither half takes it for a part of the picture.
            Assert.InRange(watcher.Pictures.Count, 45, 60);
            Assert.Equal((0, 0), (watcher.Watch.Numbers.Lost, screen.KeyFramesWanted));
            Assert.Equal(LinkWatchState.Watching, watcher.Watch.State);
        }

        /// <summary>The user holds W. It goes up over there when the way is gone, when the permission is taken back and when the stream ends, and never stays down.</summary>
        [Fact]
        public void AHeldKey_GoesUpWithTheWay()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(0.5);
            var typed = new Typed();
            screen.Stream.Input = typed;
            var input = watcher.Watch.Input;
            input.Event(Key('W', true), 0, 0, wire.A.Now);
            wire.Turn(5);
            Assert.Equal(["KeyDown W"], typed.Said);                   // it is down for as long as it is held
            wire.LosesStream = _ => true;
            wire.Turn(0.35);
            Assert.Single(typed.Said);
            wire.Turn(0.3);
            Assert.Equal(["KeyDown W", "KeyUp W"], typed.Said);
            wire.LosesStream = _ => false;                             // back in time, and W is still held
            wire.Turn(0.2);
            Assert.Equal(["KeyDown W", "KeyUp W", "KeyDown W"], typed.Said);
            screen.Stream.Input = null;
            Assert.Equal(["KeyDown W", "KeyUp W", "KeyDown W", "KeyUp W"], typed.Said);
            screen.Stream.Input = typed;
            wire.Turn(0.2);
            input.Event(Key('E', true), 0, 0, wire.A.Now);
            wire.Turn(0.1);
            Assert.Equal(["KeyDown E"], typed.Said.Skip(4));

            // The way stays away this time. A new stream has a new keyboard, on which nothing is held.
            var before = screen.Stream;
            wire.LosesStream = _ => true;
            wire.Turn(3);
            wire.LosesStream = _ => false;
            wire.Turn(3);
            Assert.NotSame(before, screen.Stream);
            Assert.Equal(["KeyDown E", "KeyUp E"], typed.Said.Skip(4));
            Assert.NotSame(input, watcher.Watch.Input);
            Assert.False(input.Event(Key('E', false), 0, 0, wire.A.Now));
            input = watcher.Watch.Input;
            screen.Stream.Input = typed;
            Assert.True(input.Event(Key('D', true), 0, 0, wire.A.Now));
            wire.Turn(0.1);
            screen.Talk.End("{\"type\":\"ended\",\"why\":\"stopped\"}");
            Assert.Equal(["KeyDown D", "KeyUp D"], typed.Said.Skip(6));
            wire.Turn(0.1);
            Assert.False(input.Event(Key('D', false), 0, 0, wire.A.Now));
            Assert.Null(watcher.Watch.Input);
            wire.Turn(1);
            Assert.Equal(8, typed.Said.Count);
        }

        // ─────────────────────────────────────────────
        //  The input of somebody who watches through a PC
        // ─────────────────────────────────────────────

        /// <summary>A talk without a stream, as one for a browser on A's page, and what comes out of it on B.</summary>
        private static (Wire Wire, LinkTalk There, LinkTalk Here, Typed Typed) Through(bool allowed = true)
        {
            var wire = new Wire();
            LinkTalk here = null;
            wire.B.Listens((talk, _) => here = talk);
            var there = wire.A.Notes(wire.A.Talks.Open());
            there.Say("ask");
            wire.Turn(0.1);
            var typed = new Typed();
            if (allowed) here.Input = typed;
            return (wire, there, here, typed);
        }

        [Fact]
        public void InputThroughAPc_ComesOutOnTheOtherOne()
        {
            var (wire, there, here, typed) = Through();
            var way = there.InputWay;
            Assert.Same(way, there.InputWay);
            way.Touch(1, PlayTouchPhase.Down, 10, 20);
            wire.Turn(0.02);
            way.Touch(1, PlayTouchPhase.Move, 30, 40);
            wire.Turn(0.02);
            way.Touch(1, PlayTouchPhase.Up, 50, 60);
            way.Touch(12, PlayTouchPhase.Down, 1, 1);                       // no such finger
            way.Point(70, 80);
            way.Apply(new PlayInputEvent(PlayInputKind.Wheel, false, 'w', 0));
            wire.Turn(0.02);
            Assert.Equal(["1 Down 10,20", "1 Move 30,40", "1 Up 50,60", "@70,80", "Wheel w"], typed.Said);
            way.Move(3, -4);
            wire.Turn(0.02);
            way.Move(1, 1);
            way.Apply(Key('W', true));
            wire.Turn(5);
            Assert.Equal(["3,-4", "1,1", "KeyDown W"], typed.Said.Skip(5));                                       // and it is still down
            Assert.Null(there.Input);
            // Nothing of it counts as a message of the talk, and a message goes beside it.
            there.Say("more");
            wire.Turn(0.1);
            Assert.Equal(["ask", "more"], wire.B.Log);
            way.Apply(Key('W', false));
            wire.Turn(1);
            int sent = wire.Talk.Count;
            wire.Turn(20);
            Assert.Equal((sent, "KeyUp W"), (wire.Talk.Count, typed.Said[^1]));                                   // nothing is held, so nothing is said
            Assert.Equal(1, wire.Clock.Timers);                        // the one that looks for a silence
        }

        /// <summary>A phone's keyboard gives 500 letters at once, and then a finger taps. A third of everything is lost. The letters come
        /// out in order, once each, and the tap behind them.</summary>
        [Theory]
        [InlineData(0.0, 0.3)]
        [InlineData(0.33, 3.0)]
        public void ALongText_ArrivesWhole(double loss, double within)
        {
            var (wire, there, _, typed) = Through();
            var random = new Random(4);
            wire.LosesTalk = (_, _) => random.NextDouble() < loss;
            string text = string.Concat(Enumerable.Range(0, 500).Select(i => (char)('a' + i % 26)));
            foreach (char c in text) there.InputWay.Apply(new PlayInputEvent(PlayInputKind.Character, false, c, 0));
            there.InputWay.Touch(0, PlayTouchPhase.Down, 5, 5);
            there.InputWay.Touch(0, PlayTouchPhase.Up, 5, 5);
            wire.Turn(within);
            Assert.Equal(text, string.Concat(typed.Said.Take(500).Select(s => s[^1])));
            Assert.Equal(["0 Down 5,5", "0 Up 5,5"], typed.Said.Skip(500));
            Assert.All(wire.Talk, m => Assert.InRange(m.Message.Length, 1, 22 + 18 + 32 * 14 + 5));
        }

        /// <summary>A finger is down and W is held. Both end with the way, with the permission and with the talk, whichever PC ends it.</summary>
        [Theory]
        [InlineData("way")]
        [InlineData("permission")]
        [InlineData("here")]
        [InlineData("there")]
        [InlineData("connection")]
        public void InputThroughAPc_EndsWithTheTalk(string end)
        {
            var (wire, there, here, typed) = Through(allowed: false);
            var way = there.InputWay;
            way.Touch(2, PlayTouchPhase.Down, 1, 1);
            wire.Turn(0.1);
            way.Touch(2, PlayTouchPhase.Up, 1, 1);
            wire.Turn(0.1);
            here.Input = typed;
            wire.Turn(0.5);
            Assert.Empty(typed.Said);                                  // what was done without permission does not come out later
            way.Touch(0, PlayTouchPhase.Down, 7, 8);
            way.Apply(Key('W', true));
            wire.Turn(1);
            Assert.Equal(["0 Down 7,8", "KeyDown W"], typed.Said);
            if (end == "way") wire.LosesTalk = (_, _) => true;
            else if (end == "permission") here.Input = null;
            else if (end == "here") here.End();
            else if (end == "there") there.End();
            else wire.Drop();
            wire.Turn(0.8);
            Assert.Equal(["0 Cancel 7,8", "KeyUp W"], typed.Said.Skip(2));
            if (end == "way") return;
            way.Touch(1, PlayTouchPhase.Down, 1, 1);
            way.Apply(Key('W', false));
            wire.Turn(30);
            Assert.Equal(4, typed.Said.Count);
            if (end == "permission") return;
            Assert.Equal((0, 0, 0), wire.Left);                        // no timer runs on for a talk that is over
            there.InputWay.Touch(1, PlayTouchPhase.Down, 1, 1);
            here.InputWay.Apply(Key('X', true));
            wire.Turn(1);
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>A text is typed while nobody may, or the permission is taken back in the middle of it. A key, a tap and a click wait
        /// behind it. Nothing of that comes out when the user allows it again, however much later, and what is new does. The answers can
        /// get lost until then. A tap alone is not repeated for as long as nobody may.</summary>
        [Theory]
        [InlineData(false, 40, false)]
        [InlineData(false, 500, false)]
        [InlineData(true, 500, false)]
        [InlineData(false, 500, true)]
        [InlineData(true, 500, true)]
        public void WhatWaits_DoesNotOutliveThePermission(bool wasAllowed, int letters, bool losesTheAnswers)
        {
            var (wire, there, here, typed) = Through(wasAllowed);
            var way = there.InputWay;
            for (int i = 0; i < letters; i++) way.Apply(new PlayInputEvent(PlayInputKind.Character, false, (ushort)('a' + i % 26), 0));
            way.Apply(Key('W', true));
            way.Apply(Key('W', false));
            way.Touch(0, PlayTouchPhase.Down, 5, 5);
            way.Point(5, 6);
            way.Apply(new PlayInputEvent(PlayInputKind.ButtonDown, false, 1, 0));
            wire.Turn(0.052);
            Assert.InRange(typed.Said.Count, wasAllowed ? 33 : 0, wasAllowed ? 400 : 0);
            here.Input = null;
            wire.LosesTalk = (from, m) => losesTheAnswers && from == wire.B;
            wire.Turn(wasAllowed ? 60 : 1);
            typed.Said.Clear();
            here.Input = typed;
            wire.Turn(0.1);
            wire.LosesTalk = (_, _) => false;
            wire.Turn(5);
            Assert.Empty(typed.Said);
            int sent = wire.Talk.Count;
            wire.Turn(60);
            Assert.Equal(sent, wire.Talk.Count);
            // The finger that went down meanwhile is none. A new one is.
            way.Touch(0, PlayTouchPhase.Up, 5, 5);
            way.Touch(0, PlayTouchPhase.Down, 7, 7);
            way.Apply(Key('A', true));
            wire.Turn(0.1);
            Assert.Equal(["0 Down 7,7", "KeyDown A"], typed.Said);

            here.Input = null;
            way.Touch(0, PlayTouchPhase.Up, 7, 7);
            way.Apply(Key('A', false));
            wire.Turn(1);
            sent = wire.Talk.Count;
            wire.Turn(60);
            Assert.Equal(sent, wire.Talk.Count);
        }

        /// <summary>The permission is taken away while a long text runs, and given again before anything of the text has met nobody: at
        /// once, or while the network stands still. The rest of the text and the click behind it do not come out. What is said after
        /// that does, also a word whose first letter brings the first answer since then.</summary>
        [Theory]
        [InlineData(0.04, 0.001, false)]
        [InlineData(0.1, 0.05, false)]
        [InlineData(0.005, 2, true)]
        [InlineData(0.1, 2, true)]
        public void APermissionGivenAgain_IsNotForTheOldText(double oneWay, double off, bool still)
        {
            for (int i = 0; i < 20; i++)
            {
                var (wire, there, here, typed) = Through();
                wire.Seconds = () => oneWay;
                var way = there.InputWay;
                for (int n = 0; n < 5000; n++) way.Apply(new PlayInputEvent(PlayInputKind.Character, false, 'a', 0));
                way.Apply(new PlayInputEvent(PlayInputKind.ButtonDown, false, 1, 0));
                wire.Turn(0.5 + i * 0.0137);
                Assert.NotEmpty(typed.Said);
                here.Input = null;
                wire.LosesTalk = (_, _) => still;
                wire.Turn(off);
                here.Input = typed;
                typed.Said.Clear();
                wire.Turn(0.02);
                wire.LosesTalk = (_, _) => false;
                wire.Turn(30);
                Assert.InRange(typed.Said.Count, 0, 64);               // what was on its way
                Assert.DoesNotContain(typed.Said, s => s.StartsWith("ButtonDown"));

                foreach (int times in new[] { 1, 0, 2 })
                {
                    for (int t = 0; t < times; t++) { here.Input = null; here.Input = typed; }
                    typed.Said.Clear();
                    foreach (char c in "a word") way.Apply(new PlayInputEvent(PlayInputKind.Character, false, c, 0));
                    wire.Turn(1);
                    Assert.Equal("a word", string.Concat(typed.Said.Select(s => s[^1])));
                }
            }
        }

        /// <summary>A character of two units is typed whole or not at all, where a long text is cut and where a capture ends in one.</summary>
        [Fact]
        public void NoEndOfAText_CutsACharacterInTwo()
        {
            foreach (bool cut in new[] { true, false })
            {
                var (wire, there, here, _) = Through(allowed: false);
                var numbers = new Numbers();
                here.Input = numbers;
                wire.Seconds = () => 0.02;
                for (int i = 0; i < 40_000; i++) there.InputWay.Apply(new PlayInputEvent(PlayInputKind.Character, false, i % 2 == 0 ? (ushort)0xD83D : (ushort)0xDE00, 0));
                wire.Turn(cut ? 60 : 0.5);
                there.InputWay.Apply(new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0));
                wire.Turn(1);
                Assert.InRange(numbers.Said.Count, cut ? 32_768 : 100, cut ? 32_768 : 1000);
                Assert.Equal(0xDE00, numbers.Said[^1]);
            }
        }

        /// <summary>The page is left while a long text is on its way, W is held, and a tap waits behind the text. W goes up at once, and
        /// what waited is gone.</summary>
        [Fact]
        public void TheEndOfACapture_DoesNotWaitBehindAText()
        {
            var (wire, there, _, typed) = Through();
            wire.Seconds = () => 0.04;
            var way = there.InputWay;
            way.Apply(Key('W', true));
            wire.Turn(0.2);
            for (int i = 0; i < 5000; i++) way.Apply(new PlayInputEvent(PlayInputKind.Character, false, 'a', 0));
            way.Apply(Key('W', false));
            way.Touch(0, PlayTouchPhase.Down, 5, 5);
            way.Touch(0, PlayTouchPhase.Up, 5, 5);
            wire.Turn(0.3);
            Assert.DoesNotContain("KeyUp W", typed.Said);
            way.Apply(new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0));
            wire.Turn(0.1);
            Assert.Equal("KeyUp W", typed.Said[^1]);
            Assert.InRange(typed.Said.Count, 40, 200);
            int said = typed.Said.Count;
            wire.Turn(5);
            Assert.Equal(said, typed.Said.Count);
            way.Apply(Key('A', true));
            wire.Turn(0.1);
            Assert.Equal("KeyDown A", typed.Said[^1]);
        }

        /// <summary>A text that is longer than may wait loses its end and has no hole. Enter behind it and the next text arrive.</summary>
        [Fact]
        public void TooLongAText_LosesItsEnd()
        {
            var (wire, there, here, _) = Through(allowed: false);
            var numbers = new Numbers();
            here.Input = numbers;
            var way = there.InputWay;
            void Say(int from, int to) { for (int i = from; i < to; i++) way.Apply(new PlayInputEvent(PlayInputKind.Character, false, (ushort)i, 0)); }
            Say(1, 40_000);
            for (int i = 0; i < 100; i++) { wire.Turn(0.02); Say(40_000 + i, 40_001 + i); }                       // there is room again
            way.Apply(Key('W', true));
            wire.Turn(30);
            int came = numbers.Said.Count - 1;
            Assert.InRange(came, 32_768, 32_769);
            Assert.Equal(Enumerable.Range(1, came).Append('W'), numbers.Said);
            Say(50_000, 50_010);
            wire.Turn(1);
            Assert.Equal(Enumerable.Range(50_000, 10), numbers.Said.Skip(came + 1));
        }

        /// <summary>It notes the code of each event.</summary>
        private sealed class Numbers : IPlayInputOutput
        {
            public readonly List<int> Said = new();
            public void Move(int x, int y) { }
            public void Point(int x, int y) { }
            public void Touch(ReadOnlySpan<PlayTouch> touches) { }
            public void Apply(in PlayInputEvent input) => Said.Add(input.Code);
        }

        /// <summary>The way stands still, and behind a text the mouse goes on. What waits has a limit, and at it the capture is over: W goes
        /// up over there although its up was among what waited.</summary>
        [Fact]
        public void WhatWaitsBehindAText_HasALimit()
        {
            var (wire, there, _, typed) = Through();
            var way = there.InputWay;
            way.Apply(Key('W', true));
            wire.Turn(0.2);
            wire.LosesTalk = (_, _) => true;
            for (int i = 0; i < 40; i++) way.Apply(new PlayInputEvent(PlayInputKind.Character, false, 'a', 0));
            way.Apply(Key('W', false));
            int most = 0;
            for (int i = 0; i < 200_000; i++)
            {
                way.Move(1, 0);
                most = Math.Max(most, Count(way, "_later"));
            }
            Assert.InRange(most, 32_768, 65_536);
            wire.LosesTalk = (_, _) => false;
            wire.Turn(1);
            Assert.Contains("KeyUp W", typed.Said);
            Assert.InRange(typed.Said.Count(s => s == "Character a"), 0, 33);
            int sent = wire.Talk.Count;
            wire.Turn(60);
            Assert.Equal(sent, wire.Talk.Count);                       // nothing is held any more
        }

        /// <summary>1,000 letters go in parts of up to 32, and not in 1,000 messages. Letters that are typed one by one go one by one.</summary>
        [Theory]
        [InlineData(0.005, 160)]
        [InlineData(0.04, 330)]
        public void AText_CostsAMessageForEachPart(double oneWay, int most)
        {
            var (wire, there, _, typed) = Through();
            wire.Seconds = () => oneWay;
            int sent = wire.Talk.Count;
            for (int i = 0; i < 1000; i++) there.InputWay.Apply(new PlayInputEvent(PlayInputKind.Character, false, (ushort)('a' + i % 26), 0));
            wire.Turn(4);
            Assert.Equal(string.Concat(Enumerable.Range(0, 1000).Select(i => (char)('a' + i % 26))), string.Concat(typed.Said.Select(s => s[^1])));
            Assert.InRange(wire.Talk.Count - sent, 2 * 1000 / 32, most);
            for (int i = 0; i < 5; i++)
            {
                there.InputWay.Apply(new PlayInputEvent(PlayInputKind.Character, false, 'z', 0));
                wire.Turn(oneWay + 0.001);
                Assert.Equal(1001 + i, typed.Said.Count);
                wire.Turn(0.5);
            }
        }

        /// <summary>Each capture's first motion is one, also after an end by the page and after one because nobody heard.</summary>
        [Fact]
        public void TheFirstMotionOfACapture_Arrives()
        {
            var (wire, there, _, typed) = Through();
            var way = there.InputWay;
            void Move(int x, int y) { way.Move(x, y); wire.Turn(0.05); }
            Move(1, 1);
            way.Apply(new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0));
            wire.Turn(0.05);
            Move(300, -200);
            Move(5, 5);
            Assert.Equal(["1,1", "300,-200", "5,5"], typed.Said);
            wire.LosesTalk = (_, _) => true;
            for (int i = 0; i < 70; i++) way.Apply(Key('W', true));
            way.Move(1000, 0);                                         // the capture is over, and this is a part of it
            wire.LosesTalk = (_, _) => false;
            wire.Turn(0.5);
            typed.Said.Clear();
            Move(7, 0);
            Assert.Equal(["7,0"], typed.Said);
        }

        // ─────────────────────────────────────────────
        //  An output that takes its time
        // ─────────────────────────────────────────────

        /// <summary>An output whose calls wait until the test lets them go on.</summary>
        private sealed class Slow(PlayInputKind at) : IPlayInputOutput
        {
            public readonly ManualResetEventSlim Reached = new(), GoesOn = new();
            public readonly ConcurrentQueue<PlayInputKind> Done = new();
            public void Move(int x, int y) { }
            public void Point(int x, int y) { }
            public void Touch(ReadOnlySpan<PlayTouch> touches) { }
            public void Apply(in PlayInputEvent input)
            {
                if (input.Kind == at)
                {
                    Reached.Set();
                    Assert.True(GoesOn.Wait(20_000));
                }
                Done.Enqueue(input.Kind);
            }
        }

        /// <summary>Real timers, and how many of their calls ran at once at most.</summary>
        private sealed class Counted : TimeProvider
        {
            private int _running;
            public int Most, Calls;
            public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period) => System.CreateTimer(s =>
            {
                Interlocked.Increment(ref Calls);
                int running = Interlocked.Increment(ref _running);
                for (int most = Volatile.Read(ref Most); running > most;) most = Interlocked.CompareExchange(ref Most, running, most);
                try { callback(s); }
                finally { Interlocked.Decrement(ref _running); }
            }, state, dueTime, period);
        }

        /// <summary>One call of the output takes a second. The timer that looks for a silence waits for it with one thread, and not with
        /// one more for each beat. Afterward it beats on.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ASlowOutput_HoldsOneThread(bool stream)
        {
            var timers = new Counted();
            var slow = new Slow(PlayInputKind.KeyDown);
            Wire wire;
            Action press;
            if (stream)
            {
                (wire, var watcher, var screen) = Both();
                screen.Instead = _ => "{\"type\":\"waiting\"}";
                wire.Turn(0.5);
                wire.B.Timers = timers;
                screen.Allow();
                wire.Turn(0.2);
                screen.Stream.Input = slow;
                press = () => watcher.Watch.Input.Event(Key('W', true), 0, 0, wire.A.Now);
            }
            else
            {
                (wire, var there, var here, _) = Through(allowed: false);
                wire.B.Timers = timers;
                here.Input = slow;
                press = () => there.InputWay.Apply(Key('W', true));
            }
            press();
            var network = Task.Run(() => wire.Turn(0.02));
            Assert.True(slow.Reached.Wait(20_000));
            await Task.Delay(1000);
            Assert.Equal(1, Volatile.Read(ref timers.Most));
            int calls = Volatile.Read(ref timers.Calls);
            slow.GoesOn.Set();
            await network.WaitAsync(TimeSpan.FromSeconds(20));
            for (int i = 0; i < 200 && Volatile.Read(ref timers.Calls) < calls + 3; i++) await Task.Delay(50);
            Assert.InRange(Volatile.Read(ref timers.Calls), calls + 3, int.MaxValue);
            wire.Drop();
        }

        /// <summary>Two threads end the same thing at once, as a user who stops the picture while the talk ends. Whichever returns
        /// first, everything that was held is up by then.</summary>
        [Theory]
        [InlineData("the stream twice")]
        [InlineData("the talk twice")]
        [InlineData("the stream and the talk")]
        [InlineData("the talk and the connection")]
        public async Task ASecondEnd_WaitsForTheFirst(string what)
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(0.5);
            var slow = new Slow(PlayInputKind.KeyUp);
            screen.Stream.Input = slow;
            foreach (char key in "WAD") watcher.Watch.Input.Event(Key(key, true), 0, 0, wire.A.Now);
            wire.Turn(0.1);
            Assert.Equal(3, slow.Done.Count);
            var (stream, talk) = (screen.Stream, screen.Talk);
            Action first = what.StartsWith("the stream") ? stream.Dispose : () => talk.End();
            Action second = what switch { "the stream twice" => stream.Dispose, "the talk and the connection" => wire.B.Talks.Close, _ => () => talk.End() };
            var one = Task.Run(first);
            Assert.True(slow.Reached.Wait(20_000));
            int doneAtTheSecond = 0;
            var two = Task.Run(() => { second(); doneAtTheSecond = slow.Done.Count; });
            await Task.WhenAny(two, Task.Delay(300));
            Assert.False(two.IsCompleted);
            slow.GoesOn.Set();
            await Task.WhenAll(one, two).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(6, doneAtTheSecond);
        }

        /// <summary>The bytes come from another PC: packets of no kind, of another length and for no talk.</summary>
        [Fact]
        public void InventedInput_DoesNoHarm()
        {
            var (wire, there, here, typed) = Through();
            var random = new Random(9);
            for (int i = 0; i < 20_000; i++)
            {
                var packet = new byte[random.Next(0, 60)];
                random.NextBytes(packet);
                if (packet.Length > 0 && random.Next(3) != 0) packet[0] = (byte)random.Next(1, 3);
                var m = LinkTalks.WriteInput(random.Next(10) == 0 ? 5 : there.Number, packet);
                (random.Next(2) == 0 ? wire.A : wire.B).Talks.Receive(m);
            }
            there.InputWay.Apply(Key('W', true));
            there.End();
            wire.Turn(30);
            Assert.Equal((0, 0, 0), wire.Left);
        }

        /// <summary>The program that takes the keys fails at letting go of them. The talk ends all the same, and its end is told.</summary>
        [Fact]
        public void AFaultWhileLettingGo_DoesNotStopTheEnd()
        {
            var (wire, watcher, screen) = Both();
            wire.Turn(0.5);
            var fails = new Fails();
            screen.Stream.Input = fails;
            watcher.Watch.Input.Event(Key('W', true), 0, 0, wire.A.Now);
            wire.Turn(0.1);
            Assert.True(fails.Down);
            screen.Talk.End("{\"type\":\"ended\",\"why\":\"stopped\"}");
            wire.Turn(0.1);
            Assert.Equal("Ended", screen.Heard[^1]);
            Assert.Equal((0, 0), (wire.B.Taken, wire.B.Attached));
            Assert.Equal((LinkWatchState.Ended, "stopped"), (watcher.Watch.State, watcher.Watch.Why));
        }

        private sealed class Fails : IPlayInputOutput
        {
            public bool Down;
            public void Move(int x, int y) { }
            public void Point(int x, int y) { }
            public void Touch(ReadOnlySpan<PlayTouch> touches) { }
            public void Apply(in PlayInputEvent input)
            {
                if (input.Kind == PlayInputKind.KeyUp) throw new InvalidOperationException("a fault of the program");
                Down = true;
            }
        }
    }
}
