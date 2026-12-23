using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Tests
{
    /// <summary>Remote Play over the link's own sockets, on 127.0.0.1.</summary>
    public partial class LinkServerTests
    {
        private const BindingFlags Inside = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;

        private static LinkServer PlayServer(params byte[] capabilities)
            => new(PeerIdentity.Generate(), new PeerTrustStore(), _ => true, capabilities.Length > 0 ? capabilities : new byte[] { 1, 0, 1 });

        private static object Field(object of, string name) => of.GetType().GetField(name, Inside).GetValue(of);

        private static object OnlyConnection(LinkServer server) => Assert.Single(((IEnumerable)Field(server, "_connections")).Cast<object>());

        /// <summary>Links the two and waits until each knows where the other one is.</summary>
        private static async Task LinkAsync(LinkServer dialer, LinkServer listener)
        {
            var status = TraceStatus(("dialer", dialer), ("listener", listener));
            int port = StartOnFreePort(listener);
            StartOnFreePort(dialer, port);
            Assert.True(await dialer.ConnectAsync("127.0.0.1", port, new[] { PadInfo() }), Why(dialer, status));
            Assert.True(await WaitUntil(() => listener.ConnectedFingerprints().Count == 1 && Field(OnlyConnection(listener), "PeerUdpEndpoint") != null, 5000),
                Traffic(("dialer", dialer), ("listener", listener)));
        }

        /// <summary>The stream's timer starts with the first linked PC, also
        /// one that shares no device, and rests once the last one is
        /// gone.</summary>
        [Fact]
        public async Task TheStreamsTimer_FollowsTheLinkedPcs()
        {
            using var listener = PlayServer();
            int begun = 0, sent = 0, changed = 0;
            using var timer = PadForge.Services.LinkStreamTimer.For(listener, () => Interlocked.Increment(ref begun), () => Interlocked.Increment(ref sent),
                () => Interlocked.Increment(ref changed));
            Assert.False(timer.Runs);
            using (var dialer = PlayServer())
            {
                int port = StartOnFreePort(listener);
                StartOnFreePort(dialer, port);
                Assert.True(await dialer.ConnectAsync("127.0.0.1", port, Array.Empty<RemotePeerDeviceInfo>()), dialer.DiagLastError);
                Assert.True(await WaitUntil(() => Volatile.Read(ref sent) > 3, 5000), $"runs={timer.Runs} connected={listener.HasConnections}");
                Assert.True(timer.Runs);
            }
            listener.Stop();
            Assert.True(await WaitUntil(() => Volatile.Read(ref changed) == 2, 5000));
            Assert.False(timer.Runs);
            int then = Volatile.Read(ref sent);
            await Task.Delay(100);
            Assert.Equal((1, then), (begun, Volatile.Read(ref sent)));
        }

        /// <summary>Stands between two linked servers. Each sends to it in
        /// place of the other, so a test sees what goes over their sockets,
        /// and loses or doubles it.</summary>
        private sealed class Between : IDisposable
        {
            private readonly Socket _asB, _asA;                        // what A sends to, and what B sends to
            private readonly IPEndPoint _a, _b;
            /// <summary>How often a datagram arrives. It gets the datagram and whether A sent it.</summary>
            public volatile Func<byte[], bool, int> Copies = (_, _) => 1;
            /// <summary>The kinds that were sent, which are the upper halves of the first bytes.</summary>
            public readonly ConcurrentDictionary<int, int> Kinds = new();

            public Between(LinkServer a, LinkServer b)
            {
                (_a, _b) = (new IPEndPoint(IPAddress.Loopback, a.Port), new IPEndPoint(IPAddress.Loopback, b.Port));
                (_asB, _asA) = (Open(), Open());
                Redirect(a, _asB);
                Redirect(b, _asA);
                Carry(_asB, _asA, _b, true);
                Carry(_asA, _asB, _a, false);
            }

            private static Socket Open()
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 4 << 20 };
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                return socket;
            }

            private static void Redirect(LinkServer server, Socket to)
            {
                var connection = OnlyConnection(server);
                connection.GetType().GetField("PeerUdpEndpoint").SetValue(connection, to.LocalEndPoint);
            }

            private void Carry(Socket from, Socket through, IPEndPoint to, bool fromA)
                => new Thread(() =>
                {
                    var buffer = new byte[65536];
                    while (true)
                    {
                        try
                        {
                            byte[] datagram = buffer[..from.Receive(buffer)];
                            Kinds.AddOrUpdate(datagram[0] >> 4, 1, (_, n) => n + 1);
                            for (int copies = Copies(datagram, fromA); copies > 0; copies--) through.SendTo(datagram, to);
                        }
                        catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset) { }      // that server is gone
                        catch (Exception e) when (e is SocketException or ObjectDisposedException) { return; }
                    }
                }) { IsBackground = true }.Start();

            public void Dispose()
            {
                _asB.Dispose();
                _asA.Dispose();
            }
        }

        /// <summary>A program that shows its screen to a linked PC, with the
        /// sender a browser session uses, on real threads and the real clock.</summary>
        private sealed class Showing
        {
            public readonly List<byte[]> Pictures = new();
            public readonly List<string> Heard = new();
            public volatile LinkTalk Talk;
            public volatile LinkStream Stream;
            public volatile bool Running;
            public LinkTalkEnd? End;
            private volatile bool _wantsKey = true;

            public Showing(LinkServer server) => server.TalkOpened = talk =>
            {
                MediaSender sender = null;
                talk.MessageArrived = json =>
                {
                    lock (Heard) Heard.Add(json);
                    var m = JsonDocument.Parse(json).RootElement;
                    if (m.GetProperty("type").GetString() != "ask") return;
                    var stream = talk.OpenStream(LinkStreamWish.Read(m).Value.Slot);
                    sender = new MediaSender(stream, stream.Plan, new RateControl(20_000_000, 20_000_000)) { KeyFrameWanted = () => _wantsKey = true };
                    stream.RtcpArrived = p => sender.OnRtcp(p);
                    (Stream, Talk, End) = (stream, talk, null);
                    talk.Say(new JsonObject { ["type"] = "allowed", ["resume"] = "token", ["stream"] = stream.Terms }.ToJsonString(), () =>
                    {
                        Running = _wantsKey = true;
                        sender.Start();
                        new Thread(() => Encode(sender, talk)) { IsBackground = true }.Start();
                    });
                };
                talk.Closed = why =>
                {
                    if (talk == Talk) (Running, End) = (false, why);
                    sender?.Dispose();
                };
            };

            private void Encode(MediaSender sender, LinkTalk talk)
            {
                var random = new Random(1);
                for (long next = MediaClock.Now; Running && talk == Talk; next += MediaClock.Second / 60)
                {
                    while (MediaClock.Now < next) Thread.Sleep(1);
                    bool key = _wantsKey;
                    _wantsKey = false;
                    byte[] picture;
                    lock (Pictures) Pictures.Add(picture = Encoded(Pictures.Count, key, key ? 60_000 : random.Next(200, 40_000), random));
                    sender.SendVideo(picture, next);
                }
            }

            private static byte[] Encoded(int index, bool key, int size, Random random)
            {
                var slice = new byte[size];
                random.NextBytes(slice);
                for (int i = 0; i < size; i++) slice[i] |= 1;
                (slice[0], slice[1], slice[2], slice[3], slice[4]) = (0, 0, 0, 1, key ? (byte)0x65 : (byte)0x41);
                for (int i = 0; i < 4; i++) slice[5 + i] = (byte)(0x80 | index >> 7 * i & 0x7F);
                return key ? [0, 0, 0, 1, 0x67, 1, 2, 3, 0, 0, 0, 1, 0x68, 4, .. slice] : slice;
            }
        }

        /// <summary>A program that watches, with a thread that turns the watching side.</summary>
        private sealed class Watching : IDisposable
        {
            private readonly Showing _showing;
            private volatile bool _ends;
            private readonly Thread _thread;
            public readonly LinkWatch Watch;
            public readonly List<(int Index, bool Key)> Shown = new();
            public readonly ConcurrentQueue<LinkWatchState> States = new();
            public volatile string Wrong;
            /// <summary>Its next picture handler fails.</summary>
            public volatile bool Fails;

            public Watching(LinkServer server, string fingerprint, Showing showing)
            {
                _showing = showing;
                Watch = new LinkWatch(() => server, fingerprint, 1920, 1080, 60)
                {
                    Ask = () => new JsonObject { ["name"] = "Desk" },
                    PictureReady = OnPicture,
                    StateChanged = States.Enqueue,
                };
                _thread = new Thread(() => { while (!_ends) { Watch.Tick(MediaClock.Now); Thread.Sleep(2); } }) { IsBackground = true };
                _thread.Start();
            }

            public int Count { get { lock (Shown) return Shown.Count; } }

            private void OnPicture(LinkPicture picture)
            {
                if (Fails) { Fails = false; throw new InvalidOperationException("a fault of the program"); }
                using (picture)
                {
                    var b = picture.Data.Span;
                    int at = 0, index = 0;
                    while ((b[at + 4] & 31) is 7 or 8) at += b[at + 4] == 0x67 ? 8 : 6;
                    for (int i = 0; i < 4; i++) index |= (b[at + 5 + i] & 0x7F) << 7 * i;
                    byte[] sent;
                    lock (_showing.Pictures) sent = _showing.Pictures[index];
                    if (!b.SequenceEqual(sent)) Wrong ??= "picture " + index + " is not the one that was sent";
                    lock (Shown)
                    {
                        if (!picture.IsKeyFrame && (Shown.Count == 0 || Shown[^1].Index != index - 1) || Shown.Count > 0 && index <= Shown[^1].Index)
                            Wrong ??= "picture " + index + " came after " + (Shown.Count == 0 ? "nothing" : Shown[^1].Index);
                        Shown.Add((index, picture.IsKeyFrame));
                    }
                }
            }

            public void Dispose()
            {
                _ends = true;
                _thread.Join(5000);
                Watch.Dispose();
            }
        }

        /// <summary>What Remote Play keeps in a server: streams, numbers, the queue for the rest, and the socket's two buffers.</summary>
        private static (bool Streams, bool Numbers, bool Aside, int Receives, int Sends) Parts(LinkServer server)
        {
            var udp = (Socket)Field(server, "_udp");
            return (Field(server, "_streams") != null, Field(server, "_streamNumbers") != null, Field(server, "_aside") != null,
                udp?.ReceiveBufferSize ?? 0, udp?.SendBufferSize ?? 0);
        }

        // ─────────────────────────────────────────────

        /// <summary>A version 6 PC links as before, whoever dials, and nothing of Remote Play is ever sent to it.</summary>
        [Theory]
        [InlineData(true, new byte[] { 1, 0 })]
        [InlineData(false, new byte[] { 1, 0 })]
        [InlineData(true, new byte[] { 1, 0, 0 })]
        public async Task AnOlderPeer_HearsNothingOfRemotePlay(bool itDials, byte[] capabilities)
        {
            using var old = PlayServer(capabilities);
            using var fresh = PlayServer();
            int opened = 0;
            old.TalkOpened = fresh.TalkOpened = _ => Interlocked.Increment(ref opened);
            await (itDials ? LinkAsync(old, fresh) : LinkAsync(fresh, old));
            using var between = new Between(fresh, old);
            string fingerprint = fresh.ConnectedFingerprints()[0];
            Assert.False(fresh.KnowsRemotePlay(fingerprint));
            Assert.Null(fresh.OpenTalk(fingerprint));
            Assert.Null(old.OpenTalk(old.ConnectedFingerprints()[0]));
            using (var watching = new Watching(fresh, fingerprint, null))
            {
                for (int i = 0; i < 20; i++)
                {
                    fresh.PushOutputEffect(fingerprint, 0, new byte[] { 1, 2, 3, 4 });
                    await Task.Delay(20);
                }
                Assert.Equal([LinkWatchState.Unsupported], watching.States);
            }
            // The rumble went over the same way, so the way was watched.
            Assert.True(await WaitUntil(() => between.Kinds.GetValueOrDefault((int)LinkMessageType.Output) >= 20 && old.DiagOutputReceived >= 20, 5000), Traffic(("old", old), ("new", fresh)));
            Assert.DoesNotContain((int)LinkMessageType.RemotePlay, between.Kinds.Keys);
            Assert.DoesNotContain((int)LinkMessageType.Stream, between.Kinds.Keys);
            Assert.Equal(0, opened);
        }

        [Fact]
        public async Task TwoPcs_TalkOverTheLink()
        {
            using var a = PlayServer();
            using var b = PlayServer(1, 0, 1, 9);                      // a later version with one more thing
            var heard = new ConcurrentQueue<string>();
            LinkTalk back = null;
            LinkTalkEnd? end = null, backEnd = null;
            b.TalkOpened = talk =>
            {
                back = talk;
                talk.MessageArrived = json => { heard.Enqueue(json); talk.Say("back " + json.Length); };
                talk.Closed = why => backEnd = why;
            };
            await LinkAsync(a, b);
            string pcB = a.ConnectedFingerprints()[0];
            Assert.True(a.KnowsRemotePlay(pcB) && b.KnowsRemotePlay(b.ConnectedFingerprints()[0]));
            Assert.False(a.KnowsRemotePlay("nobody"));
            Assert.Null(a.OpenTalk("nobody"));

            var talk = a.OpenTalk(pcB.ToUpperInvariant());
            var answers = new ConcurrentQueue<string>();
            talk.MessageArrived = answers.Enqueue;
            talk.Closed = why => end = why;
            Assert.Equal(pcB, talk.PeerFingerprint);
            Assert.True(talk.IsDirect);
            string longest = new('x', 32 * 1024);                      // the longest message is one datagram, and the link's socket takes it
            Assert.True(talk.Say(longest));
            Assert.True(talk.Say("{}"));
            Assert.True(await WaitUntil(() => answers.Count == 2, 5000), Traffic(("a", a), ("b", b)));
            Assert.Equal([longest, "{}"], heard);
            Assert.Equal(["back 32768", "back 2"], answers);
            Assert.Equal(b.ConnectedFingerprints()[0], back.PeerFingerprint);
            Assert.True(back.IsDirect);

            // The connection's end is the talk's, and the other PC finds out by its own silence.
            a.RevokePeer(pcB);
            Assert.True(await WaitUntil(() => end != null, 5000));
            Assert.Equal(LinkTalkEnd.Disconnected, end);
            Assert.False(talk.Say("{}"));
            Assert.False(a.KnowsRemotePlay(pcB));
            Assert.Null(a.OpenTalk(pcB));
            Assert.True(back.Say("{}"));
            b.Stop();
            Assert.True(await WaitUntil(() => backEnd != null, 5000));
            Assert.Equal(LinkTalkEnd.Disconnected, backEnd);
        }

        /// <summary>Pictures through both servers' sockets for three seconds, with one datagram of a hundred thrown away and one doubled.</summary>
        [Fact]
        public async Task ThePicture_SurvivesALossyWay()
        {
            using var a = PlayServer();
            using var b = PlayServer();
            var showing = new Showing(a);
            await LinkAsync(a, b);
            var before = (Parts(a), Parts(b));
            using var between = new Between(a, b);
            var dice = new Random(5);
            int thrown = 0;
            between.Copies = (datagram, _) =>
            {
                if (datagram[0] >> 4 != (int)LinkMessageType.Stream) return 1;
                lock (dice)
                {
                    int n = dice.Next(100);
                    if (n == 0) thrown++;
                    return n switch { 0 => 0, 1 => 2, _ => 1 };
                }
            };
            using (var watching = new Watching(b, b.ConnectedFingerprints()[0], showing))
            {
                Assert.True(await WaitUntil(() => watching.Count >= 180, 20_000), $"{watching.Count} pictures of {showing.Pictures.Count}, {watching.Watch.State}, " + Traffic(("a", a), ("b", b)));
                Assert.Null(watching.Wrong);
                int[] shown;                                           // pictures go on coming, so it is read before the numbers
                lock (watching.Shown) shown = watching.Shown.Select(s => s.Index).ToArray();
                var numbers = watching.Watch.Numbers;
                Assert.InRange(thrown, 10, 1000);
                Assert.InRange(numbers.Repaired, 1, thrown);
                // On a PC that stood still for a quarter of a second in between, a key frame may have been asked for.
                if (numbers.KeyFramesAsked == 0) Assert.Equal(Enumerable.Range(0, shown.Length), shown);
                Assert.InRange(numbers.RoundTrip, 0, MediaClock.Second / 10);
                Assert.Equal(LinkWatchState.Asking, watching.States.First());
                Assert.Equal(LinkWatchState.Watching, watching.Watch.State);

                // While it runs, the watching PC's socket takes a key frame at once, and the other kinds go beside the picture.
                Assert.Equal((true, true, false), (Parts(a).Streams, Parts(a).Numbers, Parts(a).Aside));
                Assert.Equal((true, true, true), (Parts(b).Streams, Parts(b).Numbers, Parts(b).Aside));
                Assert.InRange(Parts(b).Receives, 2 << 20, int.MaxValue);
                Assert.InRange(Parts(a).Sends, 1 << 20, int.MaxValue);
                Assert.Contains((int)LinkMessageType.RemotePlay, between.Kinds.Keys);
                Assert.Contains((int)LinkMessageType.Stream, between.Kinds.Keys);
            }
            // The watching side said "leave". The program that shows its screen does nothing about it here, and is told that the talk is over.
            Assert.Equal((false, false, false), (Parts(b).Streams, Parts(b).Numbers, Parts(b).Aside));
            Assert.True(await WaitUntil(() => !showing.Running, 5000));
            Assert.Equal(LinkTalkEnd.Lost, showing.End);
            lock (showing.Heard) Assert.Contains("leave", showing.Heard[^1]);
            Assert.Equal(before, (Parts(a), Parts(b)));
        }

        /// <summary>A phone's pages come and go, and a fifth of what their talks send gets lost. The other PC hears each one begin and end, once, and keeps none.</summary>
        [Fact]
        public async Task PagesThatComeAndGo_LeaveNothingBehind()
        {
            using var a = PlayServer();
            using var b = PlayServer();
            var heard = new ConcurrentQueue<string>();
            b.TalkOpened = talk =>
            {
                string ask = null;
                talk.MessageArrived = json => { ask ??= json; heard.Enqueue(json); talk.Say("allowed"); };
                talk.Closed = why => heard.Enqueue(ask + " " + why);
            };
            await LinkAsync(a, b);
            using var between = new Between(a, b);
            int sent = 0;
            between.Copies = (datagram, _) => datagram[0] >> 4 == (int)LinkMessageType.RemotePlay && Interlocked.Increment(ref sent) % 5 == 0 ? 0 : 1;
            string pcB = a.ConnectedFingerprints()[0];
            for (int i = 1; i <= 41; i++)
            {
                var talk = a.OpenTalk(pcB);
                Assert.True(talk?.Say("ask " + i));
                if (i % 2 == 0) await Task.Delay(20);
                talk.End();
            }
            int Kept(LinkServer server) => ((ICollection)Field(Field(OnlyConnection(server), "Talks"), "_talks")).Count;
            Assert.True(await WaitUntil(() => heard.Count == 82 && Kept(a) == 0 && Kept(b) == 0, 30_000), $"{heard.Count} heard, {Kept(a)} and {Kept(b)} kept, " + Traffic(("a", a), ("b", b)));
            Assert.Equal(Enumerable.Range(1, 41).SelectMany(i => new[] { "ask " + i, "ask " + i + " Lost" }).Order(), heard.Order());
        }

        /// <summary>A rumble write to a pad can take 16 ms, and one to a pad that just went away much longer. The picture goes past it, and nothing of either is lost.</summary>
        [Fact]
        public async Task ThePicture_DoesNotWaitBehindRumble()
        {
            using var a = PlayServer();
            using var b = PlayServer();
            var showing = new Showing(a);
            await LinkAsync(b, a);                                     // b has the pad, and watches a
            string pcB = a.ConnectedFingerprints()[0];
            using var watching = new Watching(b, b.ConnectedFingerprints()[0], showing);
            Assert.True(await WaitUntil(() => watching.Count >= 10, 10_000), watching.Watch.State.ToString());

            // One write that ends when ten more pictures have come. Behind a loop that waits for it, none would.
            int written = 0, waits = 0;
            bool passed = false;
            b.FrameReceived += _ =>
            {
                if (Interlocked.Increment(ref waits) == 1)
                {
                    int now = watching.Count;
                    passed = SpinWait.SpinUntil(() => watching.Count >= now + 10, 10_000);
                }
                else Thread.Sleep(5);
                Interlocked.Increment(ref written);
            };
            a.PushOutputEffect(pcB, 0, new byte[] { 1, 2, 3, 4 });
            Assert.True(await WaitUntil(() => Volatile.Read(ref written) == 1, 15_000));
            Assert.True(passed);

            // A hundred writes of 5 ms, twice as fast as they are done.
            int from = watching.Count;
            for (int i = 0; i < 100; i++)
            {
                a.PushOutputEffect(pcB, 0, new byte[] { 1, 2, 3, 4 });
                if (i % 10 == 9) await Task.Delay(25);
            }
            Assert.True(await WaitUntil(() => Volatile.Read(ref written) == 101, 10_000), written + " writes. " + Traffic(("a", a), ("b", b)));
            Assert.True(watching.Count > from);
            Assert.Null(watching.Wrong);
            Assert.Equal(0, watching.Watch.Numbers.Lost);
        }

        /// <summary>A program's handler that fails costs its picture. The link goes on reading.</summary>
        [Fact]
        public async Task AFaultInTheProgram_DoesNotStopTheLink()
        {
            using var a = PlayServer();
            using var b = PlayServer();
            var showing = new Showing(a);
            await LinkAsync(a, b);
            using var watching = new Watching(b, b.ConnectedFingerprints()[0], showing);
            Assert.True(await WaitUntil(() => watching.Count >= 5, 10_000), watching.Watch.State.ToString());
            b.DiagLastError = null;
            int from = watching.Count;
            watching.Fails = true;
            Assert.True(await WaitUntil(() => watching.Count >= from + 20, 10_000), watching.Watch.State + " " + b.DiagLastError);
            Assert.Equal("stream: InvalidOperationException a fault of the program", b.DiagLastError);
            Assert.Equal(LinkWatchState.Watching, watching.Watch.State);
            Assert.Single(b.ConnectedFingerprints());
        }

        private sealed class Typed : IPlayInputOutput
        {
            private readonly ConcurrentQueue<(ushort Code, int X)> _events = new();
            private int _x;
            public int Count => _events.Count;
            public (ushort Code, int X)[] Events => _events.ToArray();
            public void Move(int x, int y) => _x += x;
            public void Point(int x, int y) { }
            public void Apply(in PlayInputEvent input) => _events.Enqueue((input.Code, _x));
            public void Touch(ReadOnlySpan<PlayTouch> touches)
            {
                foreach (var touch in touches) _events.Enqueue(((ushort)touch.Phase, touch.X));
            }
        }

        /// <summary>The watching PC's keys and mouse go to the other PC in the stream's own datagrams, while one of a hundred is thrown away each way.</summary>
        [Fact]
        public async Task Keys_GoBesideThePicture()
        {
            using var a = PlayServer();
            using var b = PlayServer();
            var showing = new Showing(a);
            await LinkAsync(a, b);
            var dice = new Random(5);
            using var between = new Between(a, b) { Copies = (d, _) => { lock (dice) return d[0] >> 4 == (int)LinkMessageType.Stream && dice.Next(100) == 0 ? 0 : 1; } };
            using var watching = new Watching(b, b.ConnectedFingerprints()[0], showing);
            Assert.True(await WaitUntil(() => watching.Count >= 5, 10_000), watching.Watch.State.ToString());
            var typed = new Typed();
            showing.Stream.Input = typed;
            var input = watching.Watch.Input;
            input.Motion(0, 0, MediaClock.Now);                        // where the mouse's totals stand
            // The capture ends at 63 events that nobody answered. On a busy PC the answers to two batches can come late.
            int Unheard() => ((ICollection)Field(input, "_unheard")).Count;
            for (int i = 1; i <= 600; i++)
            {
                Assert.True(input.Event(new PlayInputEvent(PlayInputKind.Character, false, (ushort)i, 0), i * 3, 0, MediaClock.Now));
                if (i % 30 == 0) Assert.True(await WaitUntil(() => typed.Count == i && Unheard() == 0, 5000), $"{typed.Count} of {i}, {Unheard()} not answered");
            }
            Assert.Equal(Enumerable.Range(1, 600).Select(i => ((ushort)i, i * 3)), typed.Events);
            int from = watching.Count;
            Assert.True(await WaitUntil(() => watching.Count >= from + 10, 10_000), watching.Watch.State.ToString());
            Assert.Null(watching.Wrong);
        }

        /// <summary>However a stream ends, nothing of it stays: no number, no queue, no thread's work, and the socket's buffers are as they were.</summary>
        [Theory]
        [InlineData("leave")]
        [InlineData("revoke a")]
        [InlineData("revoke b")]
        [InlineData("stop a")]
        [InlineData("stop b")]
        public async Task AfterAStream_TheServerIsAsBefore(string how)
        {
            using var a = PlayServer();
            using var b = PlayServer();
            var showing = new Showing(a);
            await LinkAsync(a, b);
            string pcA = b.ConnectedFingerprints()[0], pcB = a.ConnectedFingerprints()[0];
            var (beforeA, beforeB) = (Parts(a), Parts(b));
            Assert.Equal((false, false, false), (beforeA.Streams, beforeA.Numbers, beforeA.Aside));
            using var watching = new Watching(b, pcA, showing);
            Assert.True(await WaitUntil(() => watching.Count >= 5, 10_000), watching.Watch.State.ToString());
            Assert.NotEqual((beforeA, beforeB), (Parts(a), Parts(b)));

            var gone = (false, false, false, 0, 0);
            if (how == "leave") watching.Watch.Dispose();
            else if (how == "revoke a") b.RevokePeer(pcA);
            else if (how == "revoke b") a.RevokePeer(pcB);
            else if (how == "stop a") a.Stop();
            else b.Stop();
            // The side where it was done is through with it when the call returns.
            if (how is "leave" or "revoke a") Assert.Equal(beforeB, Parts(b));
            if (how == "stop b") Assert.Equal(gone, Parts(b));
            if (how == "revoke b") Assert.Equal(beforeA, Parts(a));
            if (how == "stop a") Assert.Equal(gone, Parts(a));
            // The other one is told, or hears nothing for two seconds, and is through with it then.
            Assert.True(await WaitUntil(() => !showing.Running, 5000), showing.End.ToString());
            Assert.Equal(how == "stop a" ? gone : beforeA, Parts(a));
            if (how is "revoke b" or "stop a")
            {
                Assert.Equal(LinkTalkEnd.Disconnected, showing.End);
                Assert.True(await WaitUntil(() => watching.States.Contains(LinkWatchState.Interrupted), 5000));
                watching.Dispose();
                Assert.Equal(beforeB, Parts(b));
            }
            else Assert.Equal(LinkTalkEnd.Lost, showing.End);
        }

        /// <summary>A datagram of a stream is taken from the link's own socket and from nowhere else, once, and one that belongs to nothing is dropped.</summary>
        [Fact]
        public async Task AStreamsDatagram_CountsOnceAndNeverFromARelay()
        {
            using var a = PlayServer();
            using var b = PlayServer();
            await LinkAsync(a, b);
            string pcB = a.ConnectedFingerprints()[0];
            var relay = typeof(LinkServer).GetMethod("OnRelayDatagram", Inside).CreateDelegate<Action<byte[], byte[]>>(b);
            var stream = typeof(LinkServer).GetMethod("OnStreamDatagram", Inside).CreateDelegate<DatagramRoute>(b);
            var from = new IPEndPoint(IPAddress.Loopback, a.Port);
            b.DiagLastError = null;
            byte[] junk = new byte[60];
            for (int i = 0; i < 256; i++) { (junk[0], junk[1]) = (0xD1, (byte)i); stream(junk, from); }
            stream(default, from);

            // A stream by hand, whose datagrams this test keeps.
            var talksA = (LinkTalks)Field(OnlyConnection(a), "Talks");
            var talksB = (LinkTalks)Field(OnlyConnection(b), "Talks");
            int number = talksB.Host.TakeNumber();
            byte[] salt = new byte[32];
            var got = new List<byte[]>();
            var kept = new List<byte[]>();
            Assert.Equal(talksA.Host.DataKey, talksB.Host.DataKey);
            var sends = new LinkCarrier(talksA.Host.DataKey, salt, true, (byte)number, d => { kept.Add(d.ToArray()); return true; });
            talksB.Host.Attach(number, new LinkCarrier(talksB.Host.DataKey, salt, false, 0, _ => true), p => got.Add(p.ToArray()), true);
            for (int i = 0; i < 3; i++) sends.Send([1, (byte)i]);

            int opened = b.DiagDatagramsOpened;
            relay(new byte[32], kept[0]);
            Assert.Empty(got);
            stream(kept[0], from);
            stream(kept[0], from);
            Assert.Equal([[1, 0]], got);
            Assert.Equal(opened + 1, b.DiagDatagramsOpened);
            kept[1][1]++;                                              // another stream's number
            stream(kept[1], from);
            stream(junk, from);
            stream(kept[2].AsSpan(0, 10), from);
            Assert.Single(got);

            // What comes keeps the connection alive. Keepalives can get lost several times in a row on a full line.
            var connection = OnlyConnection(b);
            connection.GetType().GetField("LastActivityTicks").SetValue(connection, 1L);
            connection.GetType().GetField("LastDirectTicks").SetValue(connection, 1L);
            stream(kept[2], new IPEndPoint(IPAddress.Loopback, 9));    // the way of the link is another one
            Assert.Equal(2, got.Count);
            Assert.InRange((long)Field(connection, "LastActivityTicks"), Stopwatch.GetTimestamp() - Stopwatch.Frequency * 5, Stopwatch.GetTimestamp());
            Assert.Equal(1L, Field(connection, "LastDirectTicks"));

            talksB.Host.GiveBack(number);
            sends.Send([1, 9]);
            stream(kept[3], from);
            Assert.Equal(2, got.Count);
            Assert.Null(b.DiagLastError);
        }

        /// <summary>Over the socket it goes when there is a direct way, and never through the relay.</summary>
        [Fact]
        public async Task AStreamWithoutADirectWay_SendsNothing()
        {
            using var a = PlayServer();
            using var b = PlayServer();
            await LinkAsync(a, b);
            var connection = OnlyConnection(a);
            var host = ((LinkTalks)Field(connection, "Talks")).Host;
            var endpoint = connection.GetType().GetField("PeerUdpEndpoint");
            var way = (IPEndPoint)endpoint.GetValue(connection);
            Assert.True(host.IsDirect);
            Assert.True(host.SendStream([0xD1, 0]));

            endpoint.SetValue(connection, null);
            Assert.False(host.IsDirect);
            Assert.False(host.SendStream([0xD1, 0]));

            // A relayed link that found a way: it counts when a sealed datagram has come over it.
            endpoint.SetValue(connection, way);
            connection.GetType().GetField("RelayPeerKey").SetValue(connection, new byte[32]);
            connection.GetType().GetField("LastDirectTicks").SetValue(connection, 0L);
            Assert.False(host.IsDirect);
            connection.GetType().GetField("LastDirectTicks").SetValue(connection, 5L);
            Assert.True(host.IsDirect);

            // Nothing leaves this PC in the test host, whatever the address.
            endpoint.SetValue(connection, new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9));
            Assert.False(host.SendStream([0xD1, 0]));
            endpoint.SetValue(connection, way);
            a.Stop();
            Assert.False(host.SendStream([0xD1, 0]));
        }

        /// <summary>All 256 numbers can be out at once, and each new stream gets another one than the last.</summary>
        [Fact]
        public void TheNumbers_AreGivenOutInTurn()
        {
            using var server = PlayServer();
            var take = typeof(LinkServer).GetMethod("TakeStreamNumber", Inside).CreateDelegate<Func<int>>(server);
            var give = typeof(LinkServer).GetMethod("GiveBackStreamNumber", Inside).CreateDelegate<Action<int>>(server);
            int first = take();
            give(first);
            Assert.NotEqual(first, take());
            var rest = Enumerable.Range(0, 255).Select(_ => take()).ToList();
            Assert.Equal(255, rest.Distinct().Count());
            Assert.DoesNotContain(-1, rest);
            Assert.Equal(-1, take());
            give(77);
            Assert.Equal(77, take());
            for (int i = 0; i < 256; i++) give(i);
            Assert.Null(Field(server, "_streamNumbers"));
            give(3);
        }
    }
}
