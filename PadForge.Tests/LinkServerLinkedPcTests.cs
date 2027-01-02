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
using PadForge.Common.Input;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Engine.RemotePlay.Rtc;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Picture;
using PadForge.Services.RemotePlay.Sound;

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
            public volatile RemotePlayDisplay[] Displays = [new(FirstDisplay, 2560, 1600, true), new(SecondDisplay, 1920, 1080, false)];
            /// <summary>The newest talk of another PC.</summary>
            public volatile LinkTalk Talk;

            public Shown(Func<string, IPAddress> addressOf = null, PcSound sound = null, TouchOutput touches = null, RemotePlayDesktop desktop = null)
            {
                var host = new RemotePlayHost(Sessions, () => Displays, (display, viewer) => Watched.Enqueue((display, viewer)), sound, touches, desktop);
                using var free = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                free.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                Port = ((IPEndPoint)free.LocalEndPoint).Port;
                Link = new RemotePlayLink(Sessions, host, _ => "Living Room", addressOf ?? Server.PeerAddress, () => Port);
                Server.TalkOpened = talk =>
                {
                    Talk = talk;
                    Link.Open(talk);
                };
            }

            /// <summary>Answers the one card that waits.</summary>
            public void Allow(bool remember = false, bool input = false)
                => Assert.True(Sessions.Answer(Sessions.Entries.Single(e => e.State == RemotePlayState.Waiting).Id, true, remember, input));

            /// <summary>Turns the switch of the one device that is
            /// kept.</summary>
            public void Let(bool on) => Sessions.SetInput(Sessions.Store.Devices.Single().Id, on);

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
                var offer = new JsonObject
                {
                    ["type"] = "offer", ["turn"] = 3, ["sdp"] = sdp, ["stream"] = new JsonObject { ["width"] = 2532, ["height"] = 1170, ["rate"] = 60 },
                };
                if (from != null) offer["from"] = from;
                Assert.True(Talk.Say(offer.ToJsonString()));
            }
        }

        private static string Of(JsonElement message, string name) => message.GetProperty(name).GetString();

        /// <summary>From the request to the end. The card names the place that
        /// asks and the PC it is at. Once it is allowed, the picture is made for
        /// that PC's window and goes over the link, and it follows what is said
        /// there: another size and refresh rate, HEVC that its card decodes and
        /// one day does not, another display, a window nobody sees. Stop on this
        /// PC ends it with its reason, and nothing of it stays.</summary>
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

            watch.Resize(1280, 720, 30);
            Assert.True(await Until(() => viewer.Wish == new StreamWish(RemotePlayQuality.Best, 1280, 720, 30, 1)), viewer.Wish.ToString());
            LinkCodec hevc = new(PictureCodec.Hevc, 4096, 2176), h264 = new(PictureCodec.H264, 4096, 2304);
            watch.Codecs = [hevc, h264];
            Assert.True(await Until(() => viewer.Wish == new StreamWish(RemotePlayQuality.Best, 1280, 720, 30, 1) { Hevc = hevc, H264 = h264 }), viewer.Wish.ToString());
            watch.Codecs = default(LinkStreamWish).Codecs;
            Assert.True(await Until(() => viewer.Wish == new StreamWish(RemotePlayQuality.Best, 1280, 720, 30, 1)), viewer.Wish.ToString());
            Assert.True(watch.Say("""{"type":"rest","on":true}"""));
            Assert.True(await Until(() => viewer.Resting));
            Assert.True(watch.Say("""{"type":"view","view":{"display":"","quality":"fastest"}}"""));
            Assert.True(await Until(() => pc.Watched.Count == 1));
            Assert.True(viewer.Ended);
            Assert.True(pc.Watched.TryDequeue(out watched));
            viewer = watched.Viewer;
            Assert.Equal((FirstDisplay, new StreamWish(RemotePlayQuality.Fastest, 1280, 720, 30, 1), true), (watched.Display, viewer.Wish, viewer.Resting));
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

        /// <summary>A place at another PC whose window shows that one.</summary>
        private sealed class Television : IDisposable
        {
            private readonly LinkWatch _watch;
            public readonly ConcurrentQueue<JsonElement> Said = new();
            public StreamViewer Viewer;

            private Television(LinkServer there) => _watch = new LinkWatch(() => there, there.ConnectedFingerprints()[0], 1600, 900, 60)
            {
                Ask = () => new JsonObject { ["name"] = "Television", ["viewer"] = "tv1", ["pad"] = null, ["controllers"] = false },
                MessageArrived = json => Said.Enqueue(JsonDocument.Parse(json).RootElement),
            };

            public static async Task<Television> OfAsync(LinkServer there, Shown pc)
            {
                await LinkAsync(there, pc.Server);
                var television = new Television(there);
                Assert.True(await television.Until(() => television._watch.State == LinkWatchState.Waiting), television._watch.State.ToString());
                pc.Allow();
                Assert.True(await television.Until(() => pc.Watched.Count == 1), television._watch.State.ToString());
                Assert.True(pc.Watched.TryDequeue(out var watched));
                television.Viewer = watched.Viewer;
                return television;
            }

            public Task<bool> Until(Func<bool> done) => WaitUntil(() => { _watch.Tick(MediaClock.Now); return done(); }, 5000);

            /// <summary>Its window is minimized, or back again.</summary>
            public async Task RestsAsync(bool on)
            {
                Assert.True(_watch.Say(on ? "{\"type\":\"rest\",\"on\":true}" : "{\"type\":\"rest\",\"on\":false}"));
                Assert.True(await Until(() => Viewer.Resting == on));
            }

            public void Dispose() => _watch.Dispose();
        }

        /// <summary>A display of this PC gets another size and rate while a linked PC
        /// watches it, and one more is plugged in. That PC hears of them once, in a word
        /// of its own, and its stream goes on. "allowed" would open another
        /// one.</summary>
        [Fact]
        public async Task OtherDisplaysHere_AreSaidToALinkedPc()
        {
            using var watches = PlayServer();
            using var pc = new Shown();
            using var television = await Television.OfAsync(watches, pc);
            var (said, viewer) = (television.Said, television.Viewer);
            viewer.DisplaysChanged();                                 // the capture began, and the displays are the ones that were said
            pc.Displays = [new(FirstDisplay, 1280, 720, true, 60), pc.Displays[1], new(@"\\.\DISPLAY3", 3840, 2160, false, 144)];
            viewer.DisplaysChanged();
            viewer.DisplaysChanged();
            viewer.Held(true);
            Assert.True(await television.Until(() => Of(said.Last(), "type") == "held"));
            Assert.Equal(["allowed", "displays", "held"], said.Select(m => Of(m, "type")).SkipWhile(type => type == "waiting"));
            Assert.Equal("""[{"id":"\\\\.\\DISPLAY1","width":1280,"height":720,"main":true,"rate":60},{"id":"\\\\.\\DISPLAY2","width":1920,"height":1080,"main":false,"rate":0},{"id":"\\\\.\\DISPLAY3","width":3840,"height":2160,"main":false,"rate":144}]""",
                said.ElementAt(said.Count - 2).GetProperty("displays").GetRawText());
            Assert.Equal((false, 0), (viewer.Ended, pc.Watched.Count));
        }

        /// <summary>The window is minimized, and a display goes. The display's thread
        /// tells nobody who rests. Where somebody else looks on, the capture goes on, so
        /// nothing tells it later either. It hears of the displays once it is
        /// back.</summary>
        [Fact]
        public async Task AWindowThatComesBack_HearsOfOtherDisplays()
        {
            using var watches = PlayServer();
            using var pc = new Shown();
            using var television = await Television.OfAsync(watches, pc);
            await television.RestsAsync(true);
            pc.Displays = [pc.Displays[0]];
            await television.RestsAsync(false);
            Assert.True(await television.Until(() => Of(television.Said.Last(), "type") == "displays"));
            Assert.Equal(FirstDisplay, Of(Assert.Single(television.Said.Last().GetProperty("displays").EnumerateArray()), "id"));
        }

        /// <summary>A linked PC decodes HEVC alone, and the graphics card here has
        /// no encoder for it. No H.264 goes there. That PC hears that there is no
        /// picture.</summary>
        [Fact]
        public async Task ALinkedPcOfHevcAlone_HearsThatThereIsNoPicture()
        {
            using var watches = PlayServer();
            using var pc = new Shown();
            await LinkAsync(watches, pc.Server);
            var hevc = new LinkCodec(PictureCodec.Hevc, 4096, 2176);
            var watch = new LinkWatch(() => watches, watches.ConnectedFingerprints()[0], 1600, 900, 60)
            {
                Ask = () => new JsonObject { ["name"] = "Television", ["viewer"] = "tv1", ["pad"] = null, ["controllers"] = false },
                Codecs = [hevc],
            };
            Task<bool> Until(Func<bool> done) => WaitUntil(() => { watch.Tick(MediaClock.Now); return done(); }, 5000);
            Assert.True(await Until(() => watch.State == LinkWatchState.Waiting), watch.State.ToString());
            pc.Allow();
            Assert.True(await Until(() => pc.Watched.Count == 1), watch.State.ToString());
            Assert.True(pc.Watched.TryDequeue(out var watched));
            var viewer = watched.Viewer;
            Assert.Equal((hevc, null), (viewer.Wish.Hevc, viewer.Wish.H264));

            using var pictures = new DisplayPictures("");
            typeof(DisplayPictures).GetProperty(nameof(DisplayPictures.Gpu)).SetValue(pictures, RemotePlayPictureTests.Card.Renderer());
            Assert.True(await Until(() =>
            {
                if (!viewer.Ended) viewer.Serve(pictures, 1);
                return watch.State == LinkWatchState.Ended;
            }), watch.State.ToString());
            Assert.Equal(("failed", true), (watch.Why, viewer.Ended));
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
            Assert.True(page.Talk.Say("""{"type":"view","stream":{"width":1152,"height":720,"rate":60}}"""));
            Assert.True(await WaitUntil(() => (watched.Viewer.Wish.Long, watched.Viewer.Wish.Short) == (1152, 720), 5000), watched.Viewer.Wish.ToString());

            Assert.True(page.Talk.Say("""{"type":"leave"}"""));
            Assert.Equal("left", Of(page.Hears("ended"), "why"));
            Assert.True(browser.HearsGoodbye(TimeSpan.FromSeconds(5)));
            Assert.True(await WaitUntil(() => page.End == "Lost", 5000));
            Assert.Empty(pc.Sessions.Entries);
        }

        /// <summary>A window on this PC plays another PC's sound. A page behind a
        /// linked PC plays on a device of its own and hears that too. The linked
        /// PC's own window may play on the very PC the sound comes from, so it
        /// gets the sound without it.</summary>
        [Fact]
        public async Task ALinkedPcsWindow_GetsTheSoundWithoutWhatAWindowHerePlays()
        {
            var sound = new RemotePlaySoundTests.MadeUpPc();
            sound.Here.Set("a window", true);
            using var watches = PlayServer();
            using var pc = new Shown(sound: sound.Sound);
            await LinkAsync(watches, pc.Server);
            var page = new Behind(watches);
            Assert.True(page.Talk.Say("""{"type":"ask","viewer":"phone1"}"""));
            page.Hears("waiting");
            pc.Allow();
            page.Hears("allowed");
            using var browser = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            page.Offers(browser.Offer, null);
            browser.Take(Of(page.Hears("answer"), "sdp"));
            browser.Shake();
            Assert.True(await WaitUntil(() => sound.Captures == "output", 5000), sound.Captures);

            using var watch = new LinkWatch(() => watches, watches.ConnectedFingerprints()[0], 1600, 900, 60) { Ask = () => new JsonObject { ["viewer"] = "tv1" } };
            Task<bool> Until(Func<bool> done) => WaitUntil(() => { watch.Tick(MediaClock.Now); return done(); }, 5000);
            Assert.True(await Until(() => watch.State == LinkWatchState.Waiting), watch.State.ToString());
            Assert.Equal("output", sound.Captures);
            pc.Allow();
            Assert.True(await Until(() => sound.Captures == "[output] without"), sound.Captures);
            foreach (var entry in pc.Sessions.Entries) pc.Sessions.Stop(entry.Id);
            Assert.True(await WaitUntil(() => sound.Captures == "[output] [without]", 5000), sound.Captures);
        }

        /// <summary>A key and a finger at a linked PC. Nothing of them counts
        /// until the user of this PC lets it, and what is down then has to go
        /// down again. It goes up when the user takes that back, when the same
        /// place watches in another window, and when nothing more is heard of
        /// that PC.</summary>
        [Fact]
        public async Task WhatIsDoneAtALinkedPc_CountsWhileTheUserLetsIt()
        {
            using var screen = new TouchedScreen();
            var desk = new StandInDesktop();
            using var queue = new QueuedInput(desk);
            using var watches = PlayServer();
            using var pc = new Shown(touches: screen.Touches, desktop: desk);
            await LinkAsync(watches, pc.Server);
            LinkWatch Watch() => new(() => watches, watches.ConnectedFingerprints()[0], 1600, 900, 60) { Ask = () => new JsonObject { ["viewer"] = "tv1" } };
            LinkWatch first = Watch(), watch = first;
            Task<bool> Until(Func<bool> done) => WaitUntil(() => { first.Tick(MediaClock.Now); watch.Tick(MediaClock.Now); return done(); }, 5000);
            async Task Sends(string words)
            {
                string sent = "";
                Assert.True(await Until(() => (sent = (sent + " " + queue.Next()).Trim()) == words), $"\"{sent}\", not \"{words}\"");
            }
            void Key(bool down) => watch.Input.Event(new PlayInputEvent(down ? PlayInputKind.KeyDown : PlayInputKind.KeyUp, false, 0x41, 0x1E), 0, 0, MediaClock.Now);
            void Finger(PlayTouchPhase phase, int x) => watch.Input.Touch([new PlayTouch(0, phase, x, 0)], MediaClock.Now);

            Assert.True(await Until(() => watch.State == LinkWatchState.Waiting), watch.State.ToString());
            pc.Allow();
            Assert.True(await Until(() => watch.Input != null && pc.Watched.Count == 1), watch.State.ToString());
            Key(true);
            Finger(PlayTouchPhase.Down, 0);
            Assert.True(await Until(() => watch.Input.Unheard == 0));
            Assert.Equal("", queue.Next());

            pc.Let(true);
            Finger(PlayTouchPhase.Up, 0);
            Finger(PlayTouchPhase.Down, 32768);
            Key(true);
            await Sends("41/1E+");
            Assert.Equal("0 down 960,0", screen.Next());
            pc.Let(false);
            Assert.Equal("41/1E-", queue.Next());
            Assert.Equal("0 cancel 960,0", screen.Next());

            pc.Let(true);
            Key(true);
            await Sends("41/1E+");
            watch = Watch();
            await Sends("41/1E-");
            // The sessions are asked last: they answer once the new picture is theirs.
            Assert.True(await Until(() => watch.Input != null && pc.Watched.Count == 2 && pc.Sessions.AnyInput), watch.State.ToString());
            Key(true);
            await Sends("41/1E+");
            // Nobody ticks the watch any more, as when that PC has lost its network.
            string last = "";
            Assert.True(await WaitUntil(() => (last += queue.Next()) == "41/1E-", 5000), last);
            first.Dispose();
            watch.Dispose();
        }

        /// <summary>What a page behind a linked PC does comes beside the text of
        /// its talk. It reaches the picture that page has at that moment, and
        /// nobody while it has none. What is down goes up with that picture, with
        /// the user's word and with the talk. The question for the pointer is
        /// text, and so is its answer.</summary>
        [Fact]
        public async Task WhatAPageBehindALinkedPcDoes_ReachesThePictureItHas()
        {
            using var screen = new TouchedScreen();
            var desk = new StandInDesktop { Arrow = (true, (960, 270)) };
            using var queue = new QueuedInput(desk);
            using var between = PlayServer();
            using var pc = new Shown(touches: screen.Touches, desktop: desk);
            await LinkAsync(between, pc.Server);
            var page = new Behind(between);
            Assert.True(page.Talk.Say("""{"type":"ask","viewer":"phone1"}"""));
            page.Hears("waiting");
            Assert.Null(pc.Talk.Input);
            pc.Allow(input: true);
            Assert.True(page.Hears("allowed").GetProperty("input").GetBoolean());

            var way = page.Talk.InputWay;
            var sender = (PlayInputSender)Field(way, "_sender");
            async Task Sends(string words)
            {
                string sent = "";
                Assert.True(await WaitUntil(() => (sent = (sent + " " + queue.Next()).Trim()) == words, 5000), $"\"{sent}\", not \"{words}\"");
            }
            void Key(bool down) => way.Apply(new PlayInputEvent(down ? PlayInputKind.KeyDown : PlayInputKind.KeyUp, false, 0, 0x1E));
            Key(true);
            Key(false);
            Assert.True(await WaitUntil(() => sender.Unheard == 0, 5000));
            using var first = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            page.Offers(first.Offer, null);
            page.Hears("answer");
            Assert.Equal("", queue.Next());

            way.Point(65535, 0);
            Key(true);
            await Sends("at 1919,0 1E+");
            way.Touch(0, PlayTouchPhase.Down, 32768, 0);
            Assert.Equal("0 down 960,0", screen.Next());
            Assert.True(page.Talk.Say("""{"type":"pointer"}"""));
            Assert.Equal("""{"type":"pointer","shown":true,"x":32785,"y":16414}""", page.Hears("pointer").GetRawText());

            using var second = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            page.Offers(second.Offer, null);
            page.Hears("answer");
            Assert.Equal("1E-", queue.Next());
            Assert.Equal("0 cancel 960,0", screen.Next());
            way.Touch(0, PlayTouchPhase.Up, 0, 0);
            way.Touch(0, PlayTouchPhase.Down, 0, 0);
            Assert.Equal("0 down 0,0", screen.Next());
            Key(true);
            await Sends("1E+");
            pc.Let(false);
            Assert.Equal("1E-", queue.Next());
            Assert.Equal("0 cancel 0,0", screen.Next());
            page.Hears("input");
            // The PC in between hears so too, and forgets what waits there, as the rest of a long text.
            Assert.Null(pc.Talk.Input);
            pc.Let(true);
            page.Hears("input");
            Key(true);
            // The user of this PC may have moved the pointer meanwhile, so it goes back to where the page has it.
            await Sends("at 1919,0 1E+");
            page.Talk.End();
            await Sends("1E-");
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

        /// <summary>A window at a linked PC closes while it has no way for a
        /// picture. It says so in a talk of its own, with the token it had, and is
        /// out of Watching Now at once, or its card is gone. That raises no question
        /// on this PC. A token that is wrong, none, or another PC's ends
        /// nothing.</summary>
        [Fact]
        public async Task AWordOfLeave_InATalkOfItsOwn_EndsItsSession()
        {
            using var pc = new Shown(_ => null);
            var relay = new Relayed();
            var talks = relay.Talks = new LinkTalks(relay, () => pc.Link.Open);
            UInt128 next = 0;
            async Task Leaves(string resume)
            {
                var talk = ++next;
                var words = new JsonObject { ["type"] = "leave" };
                if (resume != null) words["resume"] = resume;
                talks.Receive(LinkTalks.WriteMessage(talk, 1, Encoding.UTF8.GetBytes(words.ToJsonString())));
                Assert.True(await WaitUntil(() => relay.Over(talk), 5000), "the talk goes on");
                Assert.Empty(relay.Said(talk));
            }
            string Asks(string peer, string viewer, bool allow, out RemotePlayLine line)
            {
                line = pc.Sessions.Ask(new RemotePlayAsk("Den", "Den", Peer: peer, Viewer: viewer));
                Assert.True(line.News.TryRead(out var news));
                if (allow) pc.Allow();
                return news.Resume;
            }
            string mine = Asks("AB12", "tv", true, out var watching), other = Asks("CD34", "tv", true, out _), card = Asks("AB12", "phone", false, out var asking);
            pc.Sessions.Lost(watching);
            Assert.Equal(3, pc.Sessions.Entries.Count);
            foreach (string wrong in new[] { null, "", "token", other })
            {
                await Leaves(wrong);
                Assert.Equal(3, pc.Sessions.Entries.Count);
            }
            await Leaves(mine);
            Assert.Equal(new[] { "CD34", "AB12" }, pc.Sessions.Entries.Select(e => e.Peer));
            await Leaves(mine);
            Assert.Equal(2, pc.Sessions.Entries.Count);
            pc.Sessions.Lost(asking);
            await Leaves(card);
            Assert.Equal("CD34", Assert.Single(pc.Sessions.Entries).Peer);
            talks.Close();
        }

        /// <summary>The PC slept for a moment while a page behind a linked PC
        /// watched it. The talk from before ends, so that the other PC begins a new
        /// one, and the page goes on without a card.</summary>
        [Fact]
        public async Task AfterASleep_APageBehindALinkedPcGoesOn()
        {
            using var between = PlayServer();
            using var pc = new Shown();
            await LinkAsync(between, pc.Server);
            var page = new Behind(between);
            Assert.True(page.Talk.Say("""{"type":"ask","name":"Pixel 8","viewer":"phone1"}"""));
            string resume = Of(page.Hears("waiting"), "resume");
            pc.Allow();
            page.Hears("allowed");
            pc.Sessions.Asleep();
            pc.Sessions.Awake();
            Assert.True(await WaitUntil(() => page.End == "Lost", 5000));
            page = new Behind(between);
            Assert.True(page.Talk.Say(new JsonObject { ["type"] = "ask", ["viewer"] = "phone1", ["resume"] = resume }.ToJsonString()));
            Assert.Equal(resume, Of(page.Hears("allowed"), "resume"));
            Assert.Equal(RemotePlayState.Allowed, pc.Sessions.Entries.Single().State);
        }

        /// <summary>The same for a linked PC's own window. It asks again by itself,
        /// and has a new picture without a card. It asks two seconds later, and
        /// again after ten when no answer came, so a busy PC gets a minute.</summary>
        [Fact]
        public async Task AfterASleep_ALinkedPcsWindowGoesOn()
        {
            using var watches = PlayServer();
            using var pc = new Shown();
            await LinkAsync(watches, pc.Server);
            using var watch = new LinkWatch(() => watches, watches.ConnectedFingerprints()[0], 1600, 900, 60) { Ask = () => new JsonObject { ["viewer"] = "tv1" } };
            Task<bool> Until(Func<bool> done) => WaitUntil(() => { watch.Tick(MediaClock.Now); return done(); }, 60000);
            Assert.True(await Until(() => watch.State == LinkWatchState.Waiting), watch.State.ToString());
            pc.Allow();
            Assert.True(await Until(() => watch.State == LinkWatchState.Starting && pc.Watched.Count == 1), watch.State.ToString());
            pc.Sessions.Asleep();
            pc.Sessions.Awake();
            Assert.True(await Until(() => watch.State == LinkWatchState.Starting && pc.Watched.Count == 2), watch.State.ToString());
            Assert.True(await Until(() => pc.Watched.First().Viewer.Ended));
            Assert.Equal(RemotePlayState.Allowed, pc.Sessions.Entries.Single().State);
        }

        /// <summary>With the stream this PC says how many pictures a second it gives
        /// at most. A viewer with a quicker screen asks for a part of its rate
        /// then. An older PadForge says nothing of it and gives 120.</summary>
        [Fact]
        public async Task ALinkedPc_HearsTheMostPicturesASecond()
        {
            using var watches = PlayServer();
            using var pc = new Shown();
            await LinkAsync(watches, pc.Server);
            var viewer = new Behind(watches);
            Assert.True(viewer.Talk.Say("""{"type":"ask","name":"Den","stream":{"slot":3,"width":2560,"height":1440,"rate":239.96,"soundFrames":4}}"""));
            viewer.Hears("waiting");
            pc.Allow();
            Assert.Equal(240, viewer.Hears("allowed").GetProperty("stream").GetProperty("rate").GetInt32());
            Assert.True(await WaitUntil(() => pc.Watched.TryDequeue(out var watched) && watched.Viewer.Wish.Fps == 240, 5000));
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
            private readonly HashSet<UInt128> _over = new();
            public LinkTalks Talks;

            /// <summary>This PC's end of that talk is gone.</summary>
            public bool Over(UInt128 talk) { lock (_said) return _over.Contains(talk); }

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
                if (m[1] == 3) lock (_said) _over.Add(BinaryPrimitives.ReadUInt128BigEndian(m.AsSpan(2)));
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
