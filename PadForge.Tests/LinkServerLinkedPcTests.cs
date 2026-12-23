using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Engine.RemotePlay.Rtc;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Tests
{
    /// <summary>What a linked PC gets when it asks to watch this one, over the
    /// link's own sockets on 127.0.0.1: the picture for its own window, and the
    /// talk alone for a browser's page behind it.</summary>
    public partial class LinkServerTests
    {
        private const string FirstDisplay = @"\\.\DISPLAY1", SecondDisplay = @"\\.\DISPLAY2";

        /// <summary>A PC that is watched, with the sessions, the host and the
        /// link's part of it that PadForge has. It has two displays, and the
        /// viewers that come to them are only listed.</summary>
        private sealed class Shown : IDisposable
        {
            public readonly LinkServer Server = PlayServer();
            public readonly RemotePlaySessions Sessions = new(new RemotePlayStore()) { On = true };
            public readonly ConcurrentQueue<(string Display, StreamViewer Viewer)> Watched = new();
            public readonly RemotePlayLink Link;
            public readonly int Port;

            public Shown(Func<string, IPAddress> addressOf = null)
            {
                var host = new RemotePlayHost(Sessions,
                    () => new RemotePlayDisplay[] { new(FirstDisplay, 2560, 1600, true), new(SecondDisplay, 1920, 1080, false) },
                    (display, viewer) => Watched.Enqueue((display, viewer)));
                using var free = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                free.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                Port = ((IPEndPoint)free.LocalEndPoint).Port;
                Link = new RemotePlayLink(Sessions, host, _ => "Living Room", addressOf ?? Server.PeerAddress, () => Port);
                Server.TalkOpened = Link.Open;
            }

            /// <summary>Answers the one card that waits.</summary>
            public void Allow(bool remember = false)
                => Assert.True(Sessions.Answer(Sessions.Entries.Single(e => e.State == RemotePlayState.Waiting).Id, true, remember));

            public void Dispose() => Server.Dispose();
        }

        /// <summary>A browser's page behind a linked PC, as that PC carries its
        /// talk.</summary>
        private sealed class Behind
        {
            private readonly BlockingCollection<JsonElement> _heard = new();
            public readonly LinkTalk Talk;
            public volatile string End;

            public Behind(LinkServer server)
            {
                Talk = server.OpenTalk(server.ConnectedFingerprints()[0]);
                Talk.MessageArrived = json => _heard.Add(JsonDocument.Parse(json).RootElement);
                Talk.Closed = why => End = why.ToString();
            }

            public JsonElement Hears(string type)
            {
                Assert.True(_heard.TryTake(out var message, 5000), "nothing came");
                Assert.Equal(type, message.GetProperty("type").GetString());
                return message;
            }

            public void Offers(string sdp, string from)
            {
                var offer = new JsonObject { ["type"] = "offer", ["turn"] = 3, ["sdp"] = sdp, ["width"] = 2532, ["height"] = 1170, ["fps"] = 60 };
                if (from != null) offer["from"] = from;
                Assert.True(Talk.Say(offer.ToJsonString()));
            }
        }

        private static string Of(JsonElement message, string name) => message.GetProperty(name).GetString();

        /// <summary>From the request to the end. The card names the place that
        /// asks and the PC it is at. Once it is allowed, the picture is made for
        /// that PC's window and goes over the link, and it follows what is said
        /// there: another size, another display, a window nobody sees. Stop on
        /// this PC ends it with its reason, and nothing of it stays.</summary>
        [Fact]
        public async Task ALinkedPc_WatchesThisOne()
        {
            using var watches = PlayServer();
            using var pc = new Shown();
            await LinkAsync(watches, pc.Server);
            var before = Parts(pc.Server);
            var said = new ConcurrentQueue<JsonElement>();
            LinkWatch Watch() => new(() => watches, watches.ConnectedFingerprints()[0], 1600, 900, 59.94)
            {
                Ask = () => new JsonObject
                {
                    ["name"] = "Television", ["viewer"] = "tv1", ["pad"] = "pad-tv1", ["controllers"] = false,
                    ["view"] = new JsonObject { ["quality"] = "best", ["display"] = SecondDisplay },
                },
                MessageArrived = json => said.Enqueue(JsonDocument.Parse(json).RootElement),
            };
            var watch = Watch();
            Task<bool> Until(Func<bool> done) => WaitUntil(() => { watch.Tick(MediaClock.Now); return done(); }, 5000);

            Assert.True(await Until(() => watch.State == LinkWatchState.Waiting), watch.State.ToString());
            var card = Assert.Single(pc.Sessions.Entries);
            Assert.Equal(("Television", "Living Room", true, false), (card.Name, card.Address, card.CanRemember, card.Controllers));
            Assert.Empty(pc.Watched);
            pc.Allow();
            Assert.True(await Until(() => pc.Watched.Count == 1), watch.State.ToString());
            Assert.True(pc.Watched.TryDequeue(out var watched));
            var viewer = watched.Viewer;
            Assert.Equal((SecondDisplay, new StreamWish(RemotePlayQuality.Best, 1600, 900, 60, 1)), (watched.Display, viewer.Wish));
            // Each PC hears the other one's reports.
            Assert.True(await Until(() => !viewer.Starting && watch.State == LinkWatchState.Starting && watch.Numbers.RoundTrip >= 0), watch.State.ToString());
            var allowed = said.Last();
            Assert.Equal(("allowed", "pad-tv1", 2), (Of(allowed, "type"), Of(allowed, "pad"), allowed.GetProperty("displays").GetArrayLength()));

            watch.Resize(1280, 720);
            Assert.True(await Until(() => viewer.Wish == new StreamWish(RemotePlayQuality.Best, 1280, 720, 60, 1)), viewer.Wish.ToString());
            Assert.True(watch.Say("""{"type":"rest","on":true}"""));
            Assert.True(await Until(() => viewer.Resting));
            Assert.True(watch.Say("""{"type":"view","view":{"display":"","quality":"fastest"}}"""));
            Assert.True(await Until(() => pc.Watched.Count == 1));
            Assert.True(viewer.Ended);
            Assert.True(pc.Watched.TryDequeue(out watched));
            viewer = watched.Viewer;
            Assert.Equal((FirstDisplay, new StreamWish(RemotePlayQuality.Fastest, 1280, 720, 60, 1), true), (watched.Display, viewer.Wish, viewer.Resting));
            viewer.Held(true);
            Assert.True(await Until(() => Of(said.Last(), "type") == "held"));
            Assert.True(said.Last().GetProperty("on").GetBoolean());

            Assert.True(pc.Sessions.Stop(card.Id));
            Assert.True(viewer.Ended);
            Assert.True(await Until(() => watch.State == LinkWatchState.Ended), watch.State.ToString());
            Assert.Equal("stopped", watch.Why);
            Assert.True(await WaitUntil(() => Parts(pc.Server) == before, 5000));

            // A PC that may not even ask hears why, and for how long.
            pc.Sessions.Pause(TimeSpan.FromHours(1));
            watch = Watch();
            Assert.True(await Until(() => watch.State == LinkWatchState.Ended), watch.State.ToString());
            Assert.Equal(("paused", 3600), (watch.Why, watch.Seconds));
            Assert.Empty(pc.Sessions.Entries);
        }

        /// <summary>A page behind another PC speaks through the link, and its
        /// browser connects to this PC itself. The answer names the address that
        /// leads to the browser, or to the PC it runs on when it names none that
        /// helps. The page's pad belongs to the PC in between, so the name it
        /// has there stays, whatever this PC keeps of that PC.</summary>
        [Theory]
        [InlineData(null)]
        [InlineData("127.0.0.1")]
        [InlineData("nowhere")]
        public async Task APageBehindALinkedPc_ConnectsToThisOne(string from)
        {
            using var between = PlayServer();
            using var pc = new Shown();
            await LinkAsync(between, pc.Server);
            var page = new Behind(between);
            Assert.True(page.Talk.Say("nonsense"));                   // no message, so it is skipped
            Assert.True(page.Talk.Say("""{"type":"ask","name":"Pixel 8","viewer":"phone1"}"""));
            Assert.Equal(JsonValueKind.Null, page.Hears("waiting").GetProperty("pad").ValueKind);
            var card = Assert.Single(pc.Sessions.Entries);
            Assert.Equal(("Pixel 8", true), (card.Name, card.Controllers));
            pc.Allow(remember: true);
            var allowed = page.Hears("allowed");
            Assert.Equal((false, "phone1"), (allowed.TryGetProperty("stream", out _), Of(allowed, "pad")));

            using var browser = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            page.Offers(browser.Offer, from);
            var answer = page.Hears("answer");
            Assert.Equal(3, answer.GetProperty("turn").GetInt32());
            Assert.Contains($" 127.0.0.1 {pc.Port} typ host", Of(answer, "sdp"));
            browser.Take(Of(answer, "sdp"));
            browser.Shake();
            Assert.True(pc.Watched.TryDequeue(out var watched));
            Assert.True(await WaitUntil(() => !watched.Viewer.Starting, 5000));
            Assert.Equal((FirstDisplay, 2532, 1170), (watched.Display, watched.Viewer.Wish.Long, watched.Viewer.Wish.Short));

            Assert.True(page.Talk.Say("""{"type":"leave"}"""));
            Assert.Equal("left", Of(page.Hears("ended"), "why"));
            Assert.True(browser.HearsGoodbye(TimeSpan.FromSeconds(5)));
            Assert.True(await WaitUntil(() => page.End == "Lost", 5000));
            Assert.Empty(pc.Sessions.Entries);
        }

        /// <summary>A page that goes away without a word keeps its permission for
        /// its return. With the token it had, it goes on without a
        /// card.</summary>
        [Fact]
        public async Task APageThatWasTornOff_GoesOnWithoutACard()
        {
            using var between = PlayServer();
            using var pc = new Shown();
            await LinkAsync(between, pc.Server);
            var page = new Behind(between);
            Assert.True(page.Talk.Say("""{"type":"ask","name":"Pixel 8","viewer":"phone1"}"""));
            string resume = Of(page.Hears("waiting"), "resume");
            pc.Allow();
            page.Hears("allowed");
            page.Talk.End();
            Assert.True(await WaitUntil(() => pc.Sessions.Entries.Single().State == RemotePlayState.Interrupted, 5000));
            page = new Behind(between);
            Assert.True(page.Talk.Say(new JsonObject { ["type"] = "ask", ["viewer"] = "phone1", ["resume"] = resume }.ToJsonString()));
            Assert.Equal(resume, Of(page.Hears("allowed"), "resume"));
            Assert.Equal(RemotePlayState.Allowed, pc.Sessions.Entries.Single().State);

            // A talk that begins with anything but a request is none.
            var other = new Behind(between);
            Assert.True(other.Talk.Say("""{"type":"view","view":{}}"""));
            Assert.True(await WaitUntil(() => other.End == "Lost", 5000));
            Assert.Single(pc.Sessions.Entries);
        }

        /// <summary>A PC that only a relay reaches is told so before anybody is
        /// asked, since no picture goes over a relay. The talk of a page behind it
        /// does, and only its picture finds no way when nothing names
        /// one.</summary>
        [Fact]
        public async Task OverARelay_APageMayAsk_AndAStreamMayNot()
        {
            using var pc = new Shown(_ => null);
            var relay = new Relayed();
            var talks = relay.Talks = new LinkTalks(relay, () => pc.Link.Open);
            void Say(uint n, UInt128 talk, string json) => talks.Receive(LinkTalks.WriteMessage(talk, n, Encoding.UTF8.GetBytes(json)));

            Say(1, 1, """{"type":"ask","name":"Den","stream":{"slot":3,"width":1920,"height":1080,"rate":60}}""");
            Assert.True(await WaitUntil(() => relay.Said(1).Length == 1, 5000));
            Assert.Equal("""{"type":"ended","why":"unreachable","seconds":0}""", relay.Said(1)[0]);
            Assert.Empty(pc.Sessions.Entries);

            Say(1, 2, """{"type":"ask","name":"Pixel 8","viewer":"phone1"}""");
            Assert.True(await WaitUntil(() => relay.Said(2).Length == 1, 5000));
            Assert.Contains("\"waiting\"", relay.Said(2)[0]);
            pc.Allow();
            Assert.True(await WaitUntil(() => relay.Said(2).Length == 2, 5000));
            Assert.Contains("\"allowed\"", relay.Said(2)[1]);
            Say(2, 2, """{"type":"offer","turn":1,"sdp":"v=0"}""");
            Assert.True(await WaitUntil(() => relay.Said(2).Length == 3, 5000));
            Assert.Equal("""{"type":"ended","why":"unreachable","seconds":0}""", relay.Said(2)[2]);
            Assert.Empty(pc.Sessions.Entries);
            talks.Close();
        }

        /// <summary>The link's end on a PC that reaches the other one through a
        /// relay. Everything it says is heard at once.</summary>
        private sealed class Relayed : ILinkHost
        {
            private readonly List<(UInt128 Talk, string Text)> _said = new();
            public LinkTalks Talks;

            public string[] Said(UInt128 talk) { lock (_said) return _said.Where(s => s.Talk == talk).Select(s => s.Text).ToArray(); }

            public string PeerFingerprint => "ab12";
            public byte[] DataKey => new byte[32];
            public bool IsDirect => false;
            public long Now => MediaClock.Now;
            public TimeProvider Timers => TimeProvider.System;
            public void OnPool(Action call) => ThreadPool.QueueUserWorkItem(_ => call());

            public void SendTalk(byte[] m)
            {
                if (m[1] == 2) return;                                 // that a message of the other PC's was heard
                if (m[1] == 1) lock (_said) _said.Add((BinaryPrimitives.ReadUInt128BigEndian(m.AsSpan(2)), Encoding.UTF8.GetString(m, LinkTalks.Header, m.Length - LinkTalks.Header)));
                var heard = m[..LinkTalks.Header];
                heard[1] = 2;
                Talks.Receive(heard);
            }

            public bool SendStream(ReadOnlySpan<byte> datagram) => false;
            public void OfferPath() { }
            public int TakeNumber() => throw new InvalidOperationException("no stream goes over a relay");
            public void Attach(int number, LinkCarrier carrier, LinkPacket received, bool watching) => throw new InvalidOperationException();
            public void GiveBack(int number) => throw new InvalidOperationException();
        }
    }
}
