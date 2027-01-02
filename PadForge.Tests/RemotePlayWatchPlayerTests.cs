using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;
using PadForge.Services.RemotePlay.Watch;
using Card = PadForge.Tests.RemotePlayPictureTests.Card;
using MediaClock = PadForge.Engine.RemotePlay.Media.MediaClock;
using Screens = PadForge.Tests.RemotePlayWatchPictureTests;
using Sounds = PadForge.Tests.RemotePlayWatchSoundTests;

namespace PadForge.Tests
{
    /// <summary>
    /// Another PC's picture from the link to the window of this one. No socket
    /// lies between the two PCs, the clock is the real one, the window is never
    /// shown, and its display is made up.
    /// </summary>
    public class RemotePlayWatchPlayerTests
    {
        private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(20);

        // ─────────────────────────────────────────────
        //  Two PCs
        // ─────────────────────────────────────────────

        /// <summary>What lies between them. It brings everything in order on one
        /// thread, as a receive loop does.</summary>
        internal sealed class Wire : IDisposable
        {
            private readonly BlockingCollection<Action> _way = new();
            public volatile bool Cut;

            public Wire() => new Thread(() => { foreach (var arrive in _way.GetConsumingEnumerable()) arrive(); }) { IsBackground = true }.Start();

            public bool Empty => _way.Count == 0;

            public void Carry(Action arrive)
            {
                try { if (!Cut) _way.Add(arrive); }
                catch (InvalidOperationException) { } // the test is over
            }

            public void Dispose() => _way.CompleteAdding();
        }

        internal sealed class Pc : ILinkHost
        {
            private sealed record End(LinkCarrier Carrier, LinkPacket Received);

            private readonly End[] _streams = new End[256];
            private readonly Wire _wire;
            private int _next;
            public readonly LinkTalks Talks;
            public Pc Other;
            public Action<LinkTalk> Opened;

            public Pc(Wire wire) => (_wire, Talks) = (wire, new LinkTalks(this, () => Opened));

            public string PeerFingerprint { get; init; } = "";
            public byte[] DataKey => new byte[32];
            public bool IsDirect => true;
            public long Now => MediaClock.Now;
            public TimeProvider Timers => TimeProvider.System;
            public void OnPool(Action call) => ThreadPool.UnsafeQueueUserWorkItem(_ => call(), null);
            public void SendTalk(byte[] message) => _wire.Carry(() => Other.Talks.Receive(message));

            public bool SendStream(ReadOnlySpan<byte> datagram)
            {
                byte[] d = datagram.ToArray();
                _wire.Carry(() =>
                {
                    if (Volatile.Read(ref Other._streams[d[1]]) is { } end && end.Carrier.Open(d, out var packet)) end.Received(packet);
                });
                return true;
            }

            public void OfferPath() { }
            public int TakeNumber() => Interlocked.Increment(ref _next) & 255;
            public void Attach(int number, LinkCarrier carrier, LinkPacket received, bool watching) => Volatile.Write(ref _streams[number], new End(carrier, received));
            public void GiveBack(int number) => Volatile.Write(ref _streams[number], null);
        }

        /// <summary>The PC that is watched. It sends the pictures the test gives
        /// it.</summary>
        internal sealed class OtherPc
        {
            private MediaSender _sender;
            public volatile LinkTalk Talk;
            public volatile LinkStream Stream;
            public readonly ConcurrentQueue<string> Heard = new();
            /// <summary>What it encodes with: the favorite of the PC that
            /// watches.</summary>
            public volatile PictureCodec Codec;
            public volatile bool WantsKey;
            public volatile int Asks, Reports;
            private volatile int _slot;

            /// <param name="answer">What it says to a request, or null when it
            /// allows each one at once.</param>
            public OtherPc(Pc pc, string answer = null) => pc.Opened = talk =>
            {
                Talk = talk;
                talk.MessageArrived = json =>
                {
                    Heard.Enqueue(json);
                    var message = JsonDocument.Parse(json).RootElement;
                    if (LinkStreamWish.Read(message) is { } wish && wish.Codecs[0].Codec != Codec) (Codec, WantsKey) = (wish.Codecs[0].Codec, true);
                    switch (message.GetProperty("type").GetString())
                    {
                        case "ask" when answer != null:
                            _slot = LinkStreamWish.Read(message).Value.Slot;
                            talk.Say(answer);
                            break;
                        case "ask": Allow(talk, LinkStreamWish.Read(message).Value.Slot); break;
                        case "leave": talk.End(); break;
                    }
                };
                talk.Closed = _ => Interlocked.Exchange(ref _sender, null)?.Dispose();
            };

            /// <summary>The user there allows the request that waits.</summary>
            public void Allow() => Allow(Talk, _slot);

            private void Allow(LinkTalk talk, int slot)
            {
                const int Rate = 100_000_000;
                Asks++;
                var stream = Stream = talk.OpenStream(slot);
                var sender = new MediaSender(stream, stream.Plan, new RateControl(Rate, Rate)) { KeyFrameWanted = () => WantsKey = true };
                stream.RtcpArrived = packet =>
                {
                    Reports++;
                    sender.OnRtcp(packet);
                };
                talk.Say(new JsonObject { ["type"] = "allowed", ["stream"] = stream.Terms }.ToJsonString(), () =>
                {
                    sender.Start();
                    WantsKey = true;
                    Volatile.Write(ref _sender, sender);
                });
            }

            /// <summary>True when everything has left.</summary>
            public bool Idle => Volatile.Read(ref _sender) is not { Waiting: > 0 };

            /// <summary>Sends a picture. False while nobody watches.</summary>
            public bool Send(byte[] picture, PictureCodec codec = PictureCodec.H264)
            {
                if (Volatile.Read(ref _sender) is not { } sender) return false;
                sender.SendVideo(picture, MediaClock.Now, codec);
                return true;
            }

            /// <summary>Sends 10 ms of sound.</summary>
            public void Send(ReadOnlyMemory<byte> opus, long time) => Volatile.Read(ref _sender)?.SendAudio(opus, time);

            /// <summary>The first byte of a key frame in each codec: a sequence
            /// parameter set of H.264, and a video parameter set of
            /// HEVC.</summary>
            public const byte H264Key = 0x67, HevcKey = 0x40;

            /// <summary>Sends a made-up picture, which <see cref="MadeUpDecoder"/>
            /// knows, and a key frame when one is wanted. Its number is in the
            /// last two bytes, none of them 0.</summary>
            public bool Send(int number)
            {
                // It wants a key frame before it is there to send. Read the other way
                // round, a picture can leave as an ordinary one and nobody can decode it.
                if (Volatile.Read(ref _sender) == null) return false;
                bool key = WantsKey;
                var codec = Codec;
                byte[] sets = [], head = [key ? (byte)0x65 : (byte)0x41];
                if (codec == PictureCodec.Hevc) head = [key ? (byte)0x26 : (byte)0x02, 1];
                if (key) sets = codec == PictureCodec.Hevc ? [0, 0, 0, 1, HevcKey, 1, 2, 0, 0, 0, 1, 0x42, 1, 3, 0, 0, 0, 1, 0x44, 1, 4] : [0, 0, 0, 1, H264Key, 1, 2, 3, 0, 0, 0, 1, 0x68, 4];
                if (!Send([.. sets, 0, 0, 0, 1, .. head, .. Enumerable.Repeat((byte)7, 600), (byte)(0x80 | number >> 7), (byte)(0x80 | number & 0x7F)], codec)) return false;
                if (key) WantsKey = false;
                return true;
            }
        }

        // ─────────────────────────────────────────────
        //  This PC
        // ─────────────────────────────────────────────

        /// <summary>A display that takes a picture every 5 ms.</summary>
        internal sealed class MadeUpDisplay(Func<StreamGpu> open, long card, bool hdr = false) : IWatchDisplay
        {
            public volatile bool Left, On, Gone;
            public bool Holds(nint window) => !Left;
            public bool Hdr => hdr;
            public long Card => card;
            public StreamGpu Open() => open();
            public void WaitForRefresh() => Thread.Sleep(5);
            public void StayOn(bool on) => On = on;
            public void Dispose() => Gone = true;
        }

        /// <summary>Knows a made-up picture by its number, and makes a gray one
        /// of that brightness.</summary>
        private sealed class MadeUpDecoder(ThisPc pc, StreamGpu gpu, PictureCodec codec) : IPictureDecoder
        {
            public volatile bool Gone;
            public PictureCodec Codec => codec;
            /// <summary>What the other PC had been told of this PC's codecs when this
            /// one was opened.</summary>
            public readonly LinkCodec[] Said = pc.Watch.Codecs;

            public bool Decode(ReadOnlySpan<byte> bytes, WatchPicture into)
            {
                const uint Staging = 3, ProcessorWrites = 0x10000;
                if (codec == PictureCodec.Hevc && pc.HevcBreaks is { } breaks)
                {
                    breaks();
                    throw new InvalidOperationException("SubmitDecoderBuffers 0x80004005");
                }
                pc.Decodes = true;
                pc.MayDecode.Wait();
                Thread.Sleep(pc.Takes);
                var (width, height) = pc.Size;
                int number = (bytes[^2] & 0x7F) << 7 | bytes[^1] & 0x7F;
                pc.Decoded.Enqueue((number, bytes[4] == (codec == PictureCodec.Hevc ? OtherPc.HevcKey : OtherPc.H264Key)));
                bool hdr = pc.SendsHdr;
                nint planes = gpu.Texture(width, height, hdr ? StreamGpu.FormatP010 : StreamGpu.FormatNv12, 0, usage: Staging, access: ProcessorWrites);
                Assert.Equal(0, gpu.Map(planes, StreamGpu.MapWrite, 0, out var mapped));
                for (int y = 0; y < height * 3 / 2; y++) mapped.Row(y, hdr ? 2 * width : width).Fill((byte)(y < height ? number : 128));
                gpu.Unmap(planes);
                if (hdr) into.Fit(gpu, width, height, PictureColors.Bt2020 with { Pq = true }, true);
                else into.Fit(gpu, width, height, PictureColors.Bt709 with { Whole = true });
                gpu.Copy(planes, into.Texture);
                Marshal.Release(planes);
                return true;
            }

            public void Dispose() => Gone = true;
        }

        /// <summary>This PC: a window that is never shown, with the player in
        /// it.</summary>
        private sealed class ThisPc : IDisposable
        {
            public const int Popup = unchecked((int)0x80000000); // WS_POPUP, without WS_VISIBLE
            private readonly Wire _wire = new();
            public readonly HwndSource Window = new(new HwndSourceParameters("PadForge test") { WindowStyle = Popup, Width = 320, Height = 180 });
            public readonly ManualResetEventSlim MayDecode = new(true);
            /// <summary>The made-up decoder has been given a picture.</summary>
            public volatile bool Decodes;
            /// <summary>The made-up decoder fails from now on in HEVC, and does this
            /// before that.</summary>
            public volatile Action HevcBreaks;
            /// <summary>The display that is looked for shows HDR, and the made-up
            /// decoder gives pictures in HDR.</summary>
            public volatile bool Hdr, SendsHdr;
            /// <summary>How many milliseconds the made-up decoder takes for a
            /// picture, and the size of it.</summary>
            public int Takes;
            public (int Width, int Height) Size = (64, 32);
            public readonly ConcurrentQueue<(int Number, bool Key)> Decoded = new();
            public readonly ConcurrentQueue<MadeUpDisplay> Displays = new();
            public readonly ConcurrentQueue<MadeUpDecoder> Decoders = new();
            public readonly ConcurrentQueue<LinkWatchState> States = new();
            public readonly OtherPc There;
            public readonly LinkWatch Watch;
            public readonly WatchPlayer Player;
            public int Shows, Moves;
            /// <summary>Why there will be no picture.</summary>
            public readonly List<string> Fails = new();
            /// <summary>What this PC takes instead, because it is too
            /// slow.</summary>
            public readonly List<WatchRoom> Lags = new();

            /// <param name="open">Opens a device for a display.</param>
            /// <param name="card">Names the graphics card of the display that is
            /// looked for.</param>
            /// <param name="decoder">Opens a decoder, or null for the made-up
            /// one.</param>
            /// <param name="speak">Opens a speaker, or null when nothing is
            /// heard.</param>
            /// <param name="mostWait">How long a picture waits for the decoder at
            /// most. It is no limit on a busy PC unless a test is about
            /// it.</param>
            /// <param name="linked">The other PC is linked.</param>
            /// <param name="answer">What the other PC says to a request in place
            /// of allowing it.</param>
            /// <param name="hevc">The largest picture in HEVC that the graphics
            /// card decodes. Nothing for one that decodes none.</param>
            /// <param name="hdr">The first display shows HDR.</param>
            public ThisPc(Func<StreamGpu> open, Func<long> card = null, DecoderMaker decoder = null, SpeakerMaker speak = null, long mostWait = long.MaxValue,
                bool linked = true, string answer = null, LinkCodec hevc = default, bool hdr = false)
            {
                Hdr = hdr;
                Pc here = new(_wire), there = new(_wire);
                (here.Other, there.Other) = (there, here);
                There = new OtherPc(there, answer);
                Watch = new LinkWatch((out LinkTalks talks) => { talks = here.Talks; return linked; }, 320, 180, 60) { StateChanged = States.Enqueue };
                Player = new WatchPlayer(Watch, _ =>
                {
                    var display = new MadeUpDisplay(open, card?.Invoke() ?? 1, Hdr);
                    Displays.Enqueue(display);
                    return display;
                }, decoder ?? ((gpu, codec, _) =>
                {
                    var made = new MadeUpDecoder(this, gpu, codec);
                    Decoders.Enqueue(made);
                    return made;
                }), speak, mostWait, _ => hevc);
                int thread = Environment.CurrentManagedThreadId;
                Player.Shows += () => { Assert.Equal(thread, Environment.CurrentManagedThreadId); Shows++; };
                Player.Moves += () => { Assert.Equal(thread, Environment.CurrentManagedThreadId); Moves++; };
                Player.Fails += why => { Assert.Equal(thread, Environment.CurrentManagedThreadId); Fails.Add(why); };
                Player.Lags += less => { Assert.Equal(thread, Environment.CurrentManagedThreadId); Lags.Add(less); };
                Window.RootVisual = Player.Element;
            }

            public MadeUpDisplay Display => Displays.Last();

            public int KeyFrames => Decoded.Count(d => d.Key);

            /// <summary>The number of the picture in the window, or -1.</summary>
            public int Number()
            {
                if (Player.Still() is not { } still) return -1;
                return (int)(Pixels(still)[0] & 0xFF);
            }

            /// <summary>Has the other PC send a picture, and waits until it is in
            /// the window and nothing else is on its way. When a key frame is
            /// wanted, it goes again.</summary>
            public void See(int number)
            {
                bool sent = false;
                Until(() =>
                {
                    if (!sent || There.WantsKey) sent = There.Send(number);
                    return Everything && !There.WantsKey && Number() == number;
                }, $"picture {number} is not in the window");
            }

            public bool Everything => There.Idle && _wire.Empty;

            public void Network(bool on) => _wire.Cut = !on;

            /// <summary>The window goes to the taskbar. It is not shown, so only
            /// its word for that changes.</summary>
            public void Minimize()
            {
                const nint Minimized = 0x20000000; // WS_MINIMIZE
                SetWindowLongPtrW(Window.Handle, Style, GetWindowLongPtrW(Window.Handle, Style) | Minimized);
            }

            /// <summary>What the other PC heard last about a rest.</summary>
            public string Rest() => There.Heard.LastOrDefault(said => said.Contains("rest"));

            public void Dispose()
            {
                MayDecode.Set();
                Player.Dispose();
                nint picture = ((HwndHost)Player.Element).Handle;
                Until(() => !IsWindow(picture), "the picture's window is still there");
                Window.Dispose();
                _wire.Dispose();
            }
        }

        internal static uint[] Pixels(BitmapSource picture)
        {
            var pixels = new uint[picture.PixelWidth * picture.PixelHeight];
            picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
            return pixels;
        }

        /// <summary>Lets the interface's thread do its work until something is
        /// true.</summary>
        internal static void Until(Func<bool> done, string what)
        {
            for (var clock = Stopwatch.StartNew(); !done(); Thread.Sleep(1))
            {
                Assert.True(clock.Elapsed < s_patience, what);
                Turn();
            }
        }

        private static void Turn() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        /// <summary>Runs a test on an interface's thread of its own.</summary>
        private static void OnSta(Action body)
        {
            Exception error = null;
            var thread = new Thread(() =>
            {
                try { body(); }
                catch (Exception e) { error = e; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(120)), "the test did not finish");
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(nint window);

        [DllImport("user32.dll")]
        private static extern nint GetWindowLongPtrW(nint window, int what);

        [DllImport("user32.dll")]
        private static extern nint SetWindowLongPtrW(nint window, int what, nint value);

        private const int Style = -16, ExtendedStyle = -20;

        // ─────────────────────────────────────────────
        //  The picture's place
        // ─────────────────────────────────────────────

        /// <summary>The picture's window takes no mouse and no focus, and has its
        /// size in pixels before anybody sees it, because the first picture is
        /// drawn while PadForge still shows its own words. In a window that is
        /// written from right to left it is not mirrored.</summary>
        [Theory]
        [InlineData(0)]
        [InlineData(0x00400000)] // WS_EX_LAYOUTRTL
        public void ThePlaceOfThePicture_IsThereBeforeItIsSeen(int extended) => OnSta(() =>
        {
            const long Child = 0x40000000, Disabled = 0x08000000, Visible = 0x10000000;
            int changed = 0;
            var host = new WatchHost(() => changed++) { Visibility = Visibility.Hidden };
            using (var window = new HwndSource(new HwndSourceParameters("PadForge test") { WindowStyle = ThisPc.Popup, ExtendedWindowStyle = extended, Width = 300, Height = 200 }))
            {
                window.RootVisual = host;
                Until(() => host.Size == (300, 200), "the picture's window has no size");
                Assert.NotEqual(0, host.Window);
                Assert.Equal(Child | Disabled, GetWindowLongPtrW(host.Window, Style) & (Child | Disabled | Visible));
                Assert.Equal(0, GetWindowLongPtrW(host.Window, ExtendedStyle));
                Assert.True(changed > 0);

                int before = host.Changes;
                host.Height = 100;
                int lower = (int)Math.Round(100 * VisualTreeHelper.GetDpi(host).DpiScaleY);
                Until(() => host.Size == (300, lower), "the picture's window keeps its old size");
                Assert.NotEqual(before, host.Changes);

                nint picture = host.Window;
                host.Dispose();
                Assert.Equal(0, host.Window);
                Assert.False(IsWindow(picture));
            }
        });

        // ─────────────────────────────────────────────
        //  From the link to the window
        // ─────────────────────────────────────────────

        /// <summary>The whole way with a real stream: the other PC's screen is in
        /// the window and in its colors, the pictures are never shown in another
        /// order, and the window is told once.</summary>
        [Fact]
        public void AnotherPcsScreen_ComesUpInTheWindow() => OnSta(() =>
        {
            const int Width = 640, Height = 360, Pictures = 40;
            using var card = new Card();
            var sent = Screens.Stream(card, Width, Height, Pictures);
            using var pc = new ThisPc(card.Gpu.Share, () => card.Gpu.Luid, (gpu, _, processor) => new WindowsDecoder(gpu, processor));
            Assert.Null(pc.Player.Still());
            Until(() => !pc.Displays.IsEmpty, "the display was not looked for"); // from here on the pictures wait for the decoder
            int last = 0;
            foreach (byte[] picture in sent)
            {
                Until(() => pc.There.Send(picture), "the other PC was not asked");
                if (pc.Player.Still() is not { } now) continue;
                int number = Screens.NumberOf(Pixels(now), 480, 270, Height);
                Assert.InRange(number, last, Pictures);
                last = number;
            }
            BitmapSource still = null;
            Until(() => (still = pc.Player.Still()) != null && Screens.NumberOf(Pixels(still), 480, 270, Height) == Pictures, "the last picture is not in the window");
            Assert.Equal((480, 270), (still.PixelWidth, still.PixelHeight));
            Assert.InRange(Screens.Worst(Pixels(still), 480, (0, 0, 480, 270), Height), 0, 6);
            Until(() => pc.Shows == 1 + pc.States.Count(s => s == LinkWatchState.Interrupted), "the window was not told, or too often");
            Assert.Empty(pc.Fails);
            Until(() => pc.Display.On, "the display may go off");
        });

        /// <summary>No display is on, so nobody knows which graphics card will
        /// show the picture. The other PC is asked all the same. A second of
        /// pictures waits for the card, and nothing has to be sent again. As many
        /// come at once when a lost packet of an old one is there.</summary>
        [Fact]
        public void PicturesThatComeBeforeTheCard_WaitForIt() => OnSta(() =>
        {
            using var card = new Card();
            bool on = false;
            using var pc = new ThisPc(card.Gpu.Share, () => Volatile.Read(ref on) ? 1 : throw new ScreenGrabberUnavailable("No display is on."));
            int number = 0;
            Until(() => pc.There.Send(number + 1) && ++number == 60, "the other PC was not asked");
            Until(() => pc.Everything, "the pictures are still on their way");
            Volatile.Write(ref on, true);
            Until(() => pc.Number() == 60, "the last picture is not in the window");
            Assert.Equal(Enumerable.Range(1, 60).Select(n => (n, n == 1)), pc.Decoded);
            Assert.False(pc.There.WantsKey);
        });

        /// <summary>A decoder can take a tenth of a second to open. The other PC
        /// is asked before that and gets its picture ready meanwhile, which finds
        /// the decoder open when it comes.</summary>
        [Fact]
        public void WhileTheDecoderOpens_TheOtherPcHasBeenAsked() => OnSta(() =>
        {
            using var card = new Card();
            using var mayOpen = new ManualResetEventSlim();
            int opens = 0;
            using var pc = new ThisPc(card.Gpu.Share, decoder: (_, _, _) =>
            {
                Interlocked.Increment(ref opens);
                mayOpen.Wait();
                throw new InvalidOperationException("none");
            });
            try { Until(() => Volatile.Read(ref opens) > 0 && pc.There.Asks > 0, "the other PC was not asked, or the decoder waits for a picture"); }
            finally { mayOpen.Set(); }
        });

        /// <summary>The first request says what the window's graphics card
        /// decodes, HEVC ahead of H.264, and so the picture is in HEVC from the
        /// start. When the card's decoder fails, the other PC hears it on the same
        /// line, and the picture goes on in H.264. Nobody is asked anew, and the
        /// window has nothing to say.</summary>
        [Fact]
        public void HevcThatFails_GoesOnInH264() => OnSta(() =>
        {
            LinkCodec h264 = default(LinkStreamWish).Codecs[0], hevc = new(PictureCodec.Hevc, 4096, 2304) { AsIs = true };
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share, hevc: hevc);
            LinkStreamWish[] Wishes() => pc.There.Heard.Select(said => LinkStreamWish.Read(JsonDocument.Parse(said).RootElement)).OfType<LinkStreamWish>().ToArray();
            pc.See(1);
            pc.See(2);
            Assert.Equal([(PictureCodec.Hevc, false), (PictureCodec.H264, true)], pc.Decoders.Select(d => (d.Codec, d.Gone))); // the second was open in case of H.264
            Assert.Equal(new[] { hevc, h264 }, Assert.Single(Wishes()).Codecs);

            pc.HevcBreaks = () => { };
            pc.See(3);
            Assert.Equal((3, true), pc.Decoded.Last());
            Assert.Equal([PictureCodec.Hevc, PictureCodec.H264, PictureCodec.H264], pc.Decoders.Select(d => d.Codec));
            Assert.Equal(h264, Assert.Single(Wishes()[1].Codecs));
            pc.See(4);
            Assert.Equal((4, false), pc.Decoded.Last());
            Assert.Equal((2, 1, 0), (Wishes().Length, pc.There.Asks, pc.Fails.Count));
        });

        /// <summary>HEVC fails in the middle of a watch, and the watch is not due for
        /// a while. The other PC is asked for H.264 before the decoder for that opens
        /// here, which can take a tenth of a second, and gets its picture ready
        /// meanwhile.</summary>
        [Fact]
        public void HevcThatFails_IsSaidBeforeTheNextDecoderOpens() => OnSta(() =>
        {
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share, hevc: new(PictureCodec.Hevc, 4096, 2304));
            pc.See(1);
            pc.HevcBreaks = () => typeof(WatchPlayer).GetField("_nextTick", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(pc.Player, MediaClock.Now + 3600 * MediaClock.Second); // the picture's thread calls this
            Until(() =>
            {
                pc.There.Send(2);
                return pc.Decoders.Count == 3;
            }, "no decoder was opened for H.264");
            Assert.Equal([2, 2, 1], pc.Decoders.Select(d => d.Said.Length));
        });

        /// <summary>The user picks H.264, and HEVC again later. The other PC hears of
        /// each on the same line, and the picture goes on. A PC that did not keep up
        /// says with both codecs what it takes now. What is on the screen is known all
        /// the time, until the stream ends.</summary>
        [Fact]
        public void APickedCodec_IsTheOneThatComes() => OnSta(() =>
        {
            LinkCodec h264 = default(LinkStreamWish).Codecs[0], hevc = new(PictureCodec.Hevc, 4096, 2304);
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share, hevc: hevc);
            void Takes(WatchTakes takes, params LinkCodec[] codecs)
            {
                pc.Player.Takes = takes;
                Until(() => pc.There.Heard.Select(said => LinkStreamWish.Read(JsonDocument.Parse(said).RootElement)).Last(wish => wish != null).Value.Codecs.SequenceEqual(codecs),
                    "the other PC did not hear of it");
            }
            void Shows(int number, PictureCodec codec)
            {
                pc.See(number);
                Until(() => pc.Player.Showing == new WatchShown(pc.Size.Width, pc.Size.Height, codec), "another picture is on the screen");
            }
            Assert.Null(pc.Player.Showing);
            Shows(1, PictureCodec.Hevc);
            Takes(new WatchTakes(WatchRoom.All, true), h264);
            Shows(2, PictureCodec.H264);
            Takes(new WatchTakes(new WatchRoom(1280, 720, 60), false), hevc with { Width = 1280, Height = 720, Rate = 60 }, h264 with { Width = 1280, Height = 720, Rate = 60 });
            Shows(3, PictureCodec.Hevc);
            Takes(new WatchTakes(WatchRoom.All, false), hevc, h264);
            Assert.Equal((1, 0), (pc.There.Asks, pc.Fails.Count));
            pc.There.Talk.End("""{"type":"ended","why":"stopped"}""");
            Until(() => pc.Player.Showing == null, "the picture of a stream that ended counts as shown");
        });

        /// <summary>The other PC hears that HDR may come from the first request on,
        /// while the window's display shows it, the graphics card decodes 10 bits and
        /// the user wants it. It hears of each change on the same line. The window is
        /// told as well, and knows then whether HDR could be seen here.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Hdr_IsSaidWhileItCanBeSeen(bool decodes) => OnSta(() =>
        {
            LinkCodec h264 = default(LinkStreamWish).Codecs[0], hevc = new(PictureCodec.Hevc, 4096, 2304);
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share, hevc: hevc with { Hdr = decodes }, hdr: true);
            bool told = false;
            pc.Player.Moves += () => told = pc.Player.HdrHere;
            LinkStreamWish[] Wishes() => pc.There.Heard.Select(said => LinkStreamWish.Read(JsonDocument.Parse(said).RootElement)).OfType<LinkStreamWish>().ToArray();
            void Says(bool hdr, bool here)
            {
                Until(() => Wishes().Last().Codecs.SequenceEqual([hevc with { Hdr = hdr && decodes }, h264]), "the other PC did not hear of it");
                Until(() => (pc.Player.HdrHere, told) == (here && decodes, here && decodes), "the window was not told");
                Until(() => pc.Player.HdrDisplay == here, "the display and the graphics card are one to the window");
            }
            void Goes(bool hdr)
            {
                var before = pc.Display;
                pc.Hdr = hdr;
                before.Left = true;
                Until(() => pc.Display != before, "the display was not looked for");
            }
            pc.See(1);
            Assert.Single(Wishes());
            Says(true, true);
            Goes(false);
            Says(false, false);
            Goes(true);
            Says(true, true);
            pc.Player.Hdr = false;
            Says(false, true);
            pc.Player.Hdr = true;
            Says(true, true);
            Assert.Equal((decodes ? 5 : 1, 1), (Wishes().Length, pc.There.Asks));
        });

        /// <summary>The other PC's screen stands still in HDR. The window goes to a
        /// display that shows none and back, the user turns HDR off and on, and the
        /// window goes to the display of another graphics card. The picture is drawn
        /// again for each, because no new one comes. A window on a display in HDR shows
        /// ordinary pictures as any other.</summary>
        [Fact]
        public void AnHdrPicture_IsDrawnForTheDisplayItIsOn() => OnSta(() =>
        {
            using var card = new Card();
            long onCard = card.Gpu.Luid;
            using var pc = new ThisPc(card.Gpu.Share, () => onCard, hdr: true);
            void Takes(bool hdr) => Until(() => pc.Player.Glass.TakesHdr == hdr, $"the window does {(hdr ? "not " : "")}take HDR");
            void Goes(bool hdr)
            {
                pc.Hdr = hdr;
                pc.Display.Left = true;
                Takes(hdr);
            }
            pc.See(1);
            Assert.Equal((false, false), (pc.Player.ShowsHdr, pc.Player.Glass.TakesHdr));
            pc.SendsHdr = true;
            pc.There.Send(2);
            Until(() => pc.Player.ShowsHdr && pc.Everything, "no picture came in HDR");
            int decoded = pc.Decoded.Count;
            Takes(true);
            Goes(false);
            Goes(true);
            pc.Player.Hdr = false;
            Takes(false);
            pc.Player.Hdr = true;
            Takes(true);
            onCard++;
            Goes(false);
            Assert.Equal((decoded, true), (pc.Decoded.Count, pc.Player.ShowsHdr));

            pc.SendsHdr = false;
            pc.See(3);
            Until(() => !pc.Player.ShowsHdr, "the ordinary picture counts as one in HDR");
            pc.SendsHdr = true;
            pc.There.Send(4);
            Until(() => pc.Player.ShowsHdr, "no picture came in HDR");
            pc.There.Talk.End("""{"type":"ended","why":"stopped"}""");
            Until(() => !pc.Player.ShowsHdr, "the picture of a stream that ended counts as shown");
        });

        /// <summary>The user makes the window wider, or wants no black beside the
        /// picture, while the other PC's screen stands still. The last picture is
        /// drawn again for that.</summary>
        [Fact]
        public void AnotherSizeAndAnotherFit_NeedNoNewPicture() => OnSta(() =>
        {
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share);
            void Lies(int across, int down, bool fill)
            {
                var at = WatchCard.Place(pc.Size.Width, pc.Size.Height, across, down, fill);
                Until(() => pc.Player.Glass?.At == at, $"the picture does not lie at {at}");
            }
            pc.See(10);
            int decoded = pc.Decoded.Count;
            Assert.False(pc.Player.Fill);
            Lies(320, 180, false);
            pc.Player.Fill = true;
            Lies(320, 180, true);
            pc.Player.Element.Width = 100;
            Lies((int)Math.Round(100 * VisualTreeHelper.GetDpi(pc.Player.Element).DpiScaleX), 180, true);
            pc.Player.Fill = false;
            Lies((int)Math.Round(100 * VisualTreeHelper.GetDpi(pc.Player.Element).DpiScaleX), 180, false);
            Assert.Equal(decoded, pc.Decoded.Count);
        });

        /// <summary>The network stands still for more than a second, and so does
        /// the other PC's screen. When it is back, the window is told to show the
        /// picture again, although no new one comes.</summary>
        [Fact]
        public void AfterAGap_TheWindowIsToldAgain() => OnSta(() =>
        {
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share);
            pc.See(10);
            Until(() => pc.Shows > 0, "the window was not told");
            pc.Network(false);
            Until(() => pc.States.Contains(LinkWatchState.Interrupted), "nobody noticed");
            int shows = pc.Shows;
            pc.Network(true);
            Until(() =>
            {
                if (pc.There.WantsKey) pc.There.Send(10); // when it took so long that it was asked for anew
                return pc.Shows > shows;
            }, "the window was not told again");
            Until(() => pc.Number() == 10, "it is another picture");
        });

        /// <summary>This PC decodes slower than the other one sends. Pictures
        /// that have waited for a quarter of a second are left out, all of them,
        /// and a key frame of the other PC's screen as it is now comes in their
        /// place. The picture would stay late otherwise.</summary>
        [Fact]
        public void OnAPcThatIsTooSlow_ThePictureDoesNotStayLate() => OnSta(() =>
        {
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share, mostWait: 250 * MediaClock.Millisecond);
            pc.See(1);
            int before = pc.Decoded.Count;
            pc.MayDecode.Reset();
            for (int number = 2; number < 20; number++) pc.There.Send(number);
            Until(() => pc.Everything, "the pictures are still on their way");
            Thread.Sleep(300);
            Assert.False(pc.There.WantsKey);
            pc.There.Send(20);
            Until(() => pc.There.WantsKey, "no key frame was asked for");
            pc.MayDecode.Set();
            pc.See(21);
            var decoded = pc.Decoded.Skip(before).ToArray();
            Assert.Equal((2, false), decoded[0]);
            Assert.All(decoded.Skip(1), picture => Assert.Equal((21, true), picture));
        });

        /// <summary>The other PC sends 50 pictures a second, and this one decodes
        /// 25. After some seconds the window hears what it takes
        /// instead.</summary>
        [Fact]
        public void APcThatStaysTooSlow_TakesLess() => OnSta(() =>
        {
            const long Tenth = MediaClock.Second / 10;
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share) { Takes = 40, Size = (1280, 720) };
            int number = 0;
            long next = 0;
            Until(() =>
            {
                // A busy PC that comes here late sends no more than 60 in a second.
                for (long now = MediaClock.Now; next <= now && pc.There.Send(++number); next += MediaClock.Second / 50) next = Math.Max(next, now - Tenth);
                return pc.Lags.Count > 0;
            }, "the window was not told");
            Assert.Equal(WatchRoom.All with { Width = 960, Height = 540 }, pc.Lags[0]);
        });

        /// <summary>The window goes to a display of another graphics card. The
        /// picture stays in it until the new card has a whole one. A display of
        /// the same card changes nothing about the picture. The window is told of
        /// each, since it may have another refresh rate.</summary>
        [Fact]
        public void AnotherDisplay_TakesThePictureAlong() => OnSta(() =>
        {
            using var card = new Card();
            long onCard = card.Gpu.Luid;
            using var pc = new ThisPc(card.Gpu.Share, () => onCard);
            pc.See(10);
            int keys = pc.KeyFrames;

            var first = pc.Display;
            first.Left = true;
            Until(() => pc.Displays.Count == 2 && first.Gone, "the other display was not looked for");
            Until(() => pc.Moves == 2, "the window was not told of the other display");
            pc.See(11);
            Assert.Single(pc.Decoders);
            Assert.Equal(keys, pc.KeyFrames);

            onCard++;
            pc.Display.Left = true;
            Until(() => pc.Decoders.Count == 2, "the other card has no decoder");
            Assert.True(pc.Decoders.First().Gone);
            Until(() => pc.Number() == 11, "the last picture is gone");
            pc.See(12);
            Assert.Equal((12, true), pc.Decoded.Last());
            Assert.Empty(pc.Fails);
            Assert.Equal(3, pc.Moves);
        });

        /// <summary>The graphics card is away for a moment, as when its driver is
        /// updated. The picture comes back by itself with a key frame, and the
        /// window has nothing to say.</summary>
        [Fact]
        public void AfterTheCardWasAway_ThePictureComesBack() => OnSta(() =>
        {
            using var card = new Card();
            bool away = false;
            using var pc = new ThisPc(() =>
            {
                if (!Volatile.Read(ref away)) return card.Gpu.Share();
                Volatile.Write(ref away, false);
                throw new InvalidOperationException("0x887A0005");
            });
            pc.See(10);
            int keys = pc.KeyFrames;
            Volatile.Write(ref away, true);
            pc.Display.Left = true;
            Until(() => !Volatile.Read(ref away), "the card was not looked for");
            pc.See(11);
            Assert.Equal((11, true), pc.Decoded.Last());
            Assert.True(pc.KeyFrames > keys);
            Assert.Equal((2, true, 0), (pc.Decoders.Count, pc.Decoders.First().Gone, pc.Fails.Count));
        });

        /// <summary>This PC cannot decode the picture in either way. The window
        /// hears of it once, although more pictures come until it ends the
        /// watch.</summary>
        [Fact]
        public void APictureThatCannotBeDecoded_IsSaidOnce() => OnSta(() =>
        {
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share, decoder: (_, _, _) => throw new InvalidOperationException("none"));
            int number = 0;
            Until(() =>
            {
                pc.There.Send(++number);
                return pc.Fails.Count > 0;
            }, "the window was not told");
            int reports = pc.There.Reports;
            Until(() =>
            {
                pc.There.Send(++number);
                return pc.There.Reports > reports + 3;
            }, "the connection does not go on");
            Assert.Equal([WatchPlayer.NoDecoder], pc.Fails);
            Assert.Equal(0, pc.Shows);
            Until(() => !pc.Display.On, "the display is kept on for nothing");
        });

        /// <summary>The graphics card gives no device for as long as ten tries
        /// take, as after an update of its driver that went wrong. The window
        /// hears once that it is the card. No decoder was tried, so nothing is
        /// said about Windows' own.</summary>
        [Fact]
        public void AGraphicsCardThatIsGone_IsSaidAsThat() => OnSta(() =>
        {
            int opened = 0, decoders = 0;
            using var pc = new ThisPc(() =>
            {
                Interlocked.Increment(ref opened);
                throw new InvalidOperationException("0x887A0004");
            }, decoder: (_, _, _) => throw new InvalidOperationException($"decoder {++decoders}"));
            Until(() => pc.Fails.Count > 0, "the window was not told");
            Assert.Equal([WatchPlayer.NoGraphics], pc.Fails);
            Assert.Equal((10, 0), (Volatile.Read(ref opened), decoders));
        });

        /// <summary>Nobody sees a minimized window, so the other PC is asked to
        /// send nothing, and to go on when it is back. The display may go off
        /// meanwhile.</summary>
        [Fact]
        public void AMinimizedWindow_LetsTheOtherPcRest() => OnSta(() =>
        {
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share);
            pc.See(10);
            Until(() => pc.Display.On, "the display may go off");
            Assert.Null(pc.Rest());
            pc.Minimize();
            Until(() => pc.Rest() == "{\"type\":\"rest\",\"on\":true}" && !pc.Display.On, "the other PC does not rest");
            // Windows takes that bit back only from a window that it shows. So the picture goes to another one.
            using var other = new HwndSource(new HwndSourceParameters("PadForge test") { WindowStyle = ThisPc.Popup, Width = 320, Height = 180 });
            pc.Window.RootVisual = null;
            other.RootVisual = pc.Player.Element;
            Until(() => pc.Rest() == "{\"type\":\"rest\",\"on\":false}" && pc.Display.On, "the other PC still rests");
        });

        /// <summary>The graphics driver holds the player for so long that the
        /// watch has asked anew and a picture has come by the time it looks again.
        /// It sees no state in between. The other PC is asked to rest all the same,
        /// since its new picture knows nothing of the window.</summary>
        [Fact]
        public void AMinimizedWindow_LetsANewStreamRestToo() => OnSta(() =>
        {
            const string Rests = "{\"type\":\"rest\",\"on\":true}";
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share);
            pc.See(10);
            pc.Minimize();
            Until(() => pc.Rest() == Rests, "the other PC does not rest");
            Until(() => pc.Watch.State == LinkWatchState.Watching && pc.Everything, "something is on its way");
            var before = pc.Watch.Input;
            pc.MayDecode.Reset();
            pc.Decodes = false;
            Assert.True(pc.There.Send(11));
            Until(() => pc.Decodes, "nothing is decoded");
            pc.Network(false);
            // LinkWatch gives a stream up that was silent for two seconds, by this clock.
            long cut = MediaClock.Now;
            Until(() => MediaClock.Now - cut > 2 * MediaClock.Second + 100 * MediaClock.Millisecond, "the clock stands still");
            bool came = false;
            pc.Watch.StateChanged = state =>
            {
                pc.States.Enqueue(state);
                if (state != LinkWatchState.Interrupted || came) return;
                pc.Network(true);
                came = SpinWait.SpinUntil(() =>
                {
                    if (pc.There.WantsKey) pc.There.Send(12);
                    return pc.Watch.Numbers.Pictures > 0;
                }, s_patience);
            };
            int states = pc.States.Count;
            pc.MayDecode.Set();
            Until(() => pc.States.Count >= states + 2, "nobody noticed");
            Assert.True(came);
            Assert.Equal([LinkWatchState.Interrupted, LinkWatchState.Watching], pc.States.Skip(states).Take(2));
            Assert.NotSame(before, pc.Watch.Input);
            Until(() => pc.There.Heard.Count(said => said == Rests) == 2, "the other PC does not rest");
        });

        /// <summary>The window is at rest while somebody at the other PC is asked,
        /// and is restored on another display. That takes a while, and the stream is
        /// there before the player looks at the watch again. The other PC has the
        /// stream at rest, since it was told so on that line, and has to hear that
        /// the window is back. So it is when the player learns only then that
        /// somebody is asked.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AWindowRestoredWhileTheyAllowIt_RestsNoLonger(bool asksLate) => OnSta(() =>
        {
            const string Waits = """{"type":"waiting","seconds":60}""";
            using var card = new Card();
            using var opens = new ManualResetEventSlim(false);
            bool minimized = false, opening = false;
            using var pc = new ThisPc(card.Gpu.Share, () =>
            {
                if (Volatile.Read(ref minimized))
                {
                    Volatile.Write(ref opening, true);
                    opens.Wait();
                }
                return 1;
            }, answer: asksLate ? "{}" : Waits);
            Until(() => pc.Watch.State == (asksLate ? LinkWatchState.Asking : LinkWatchState.Waiting) && !pc.Displays.IsEmpty, "nobody is asked");
            Volatile.Write(ref minimized, true);
            pc.Minimize();
            Until(() => pc.Rest() == "{\"type\":\"rest\",\"on\":true}", "the other PC does not rest");
            pc.Display.Left = true;
            // Windows takes that bit back only from a window that it shows. So the picture goes to another one.
            using var other = new HwndSource(new HwndSourceParameters("PadForge test") { WindowStyle = ThisPc.Popup, Width = 320, Height = 180 });
            pc.Window.RootVisual = null;
            other.RootVisual = pc.Player.Element;
            Until(() => Volatile.Read(ref opening), "the window is not back");
            try
            {
                if (asksLate) pc.There.Talk.Say(Waits);
                else
                {
                    pc.There.Allow();
                    Until(() => pc.Watch.Input != null, "no stream came");
                }
                Until(() => pc.Everything, "something is on its way");
                Assert.Equal("{\"type\":\"rest\",\"on\":true}", pc.Rest());
            }
            finally { opens.Set(); }
            Until(() => pc.Rest() == "{\"type\":\"rest\",\"on\":false}", "the other PC still rests");
        });

        /// <summary>The player wakes as often as something can be due. A stream
        /// needs that every 5 ms. While the other PC is looked for, or asked for
        /// an answer, it is ten times a second. It is four times while somebody
        /// there is asked, or while the window here is minimized. After the end
        /// it sleeps.</summary>
        [Theory]
        [InlineData(LinkWatchState.Unlinked, 10)]
        [InlineData(LinkWatchState.Asking, 10)]
        [InlineData(LinkWatchState.Interrupted, 10)]
        [InlineData(LinkWatchState.Waiting, 4)]
        [InlineData(LinkWatchState.Watching, 4)]
        [InlineData(LinkWatchState.Ended, 0)]
        public void WithNothingDue_ThePlayerSleeps(LinkWatchState state, int aSecond) => OnSta(() =>
        {
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share, linked: state != LinkWatchState.Unlinked,
                answer: state == LinkWatchState.Waiting ? """{"type":"waiting","seconds":60}""" : state == LinkWatchState.Asking ? "{}" : null);
            switch (state)
            {
                case LinkWatchState.Interrupted:
                    pc.See(1);
                    pc.Network(false);
                    Until(() => pc.Watch.Input == null, "the stream runs on");
                    break;
                case LinkWatchState.Watching:
                    pc.See(1);
                    pc.Minimize();
                    Until(() => pc.Rest() != null, "the other PC does not rest");
                    break;
                case LinkWatchState.Ended:
                    pc.See(1);
                    pc.There.Talk.End("""{"type":"ended","why":"stopped"}""");
                    break;
            }
            Until(() => pc.Watch.State == state, "it does not come to that");
            int before = pc.Player.Turns;
            var clock = Stopwatch.StartNew();
            Thread.Sleep(2000);
            int turns = pc.Player.Turns - before;
            Assert.InRange(turns, 0, 1.5 * aSecond * clock.Elapsed.TotalSeconds + 2); // half as many again, for a timer that comes early
        });

        /// <summary>A key comes up as the window goes to the taskbar, and the
        /// other PC has not heard of it. The player stays awake to say it again,
        /// because the key is down over there.</summary>
        [Fact]
        public void AKeyThatIsNotHeardYet_KeepsThePlayerAwake() => OnSta(() =>
        {
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share);
            pc.See(1);
            Assert.True(pc.Watch.Input.Event(new PlayInputEvent(PlayInputKind.KeyUp, false, 0x41, 0x1E), 0, 0, MediaClock.Now)); // nobody takes it there
            pc.Minimize();
            Until(() => pc.Rest() != null, "the other PC does not rest");
            int before = pc.Player.Turns;
            Until(() => pc.Player.Turns - before > 500, "it sleeps");
        });

        /// <summary>The player sleeps, here after the end. What the other PC says
        /// wakes it at once, and so does its own window that goes to the taskbar
        /// or comes back.</summary>
        [Fact]
        public void AMessageAndTheWindow_WakeThePlayer() => OnSta(() =>
        {
            using var card = new Card();
            using var pc = new ThisPc(card.Gpu.Share);
            pc.See(1);
            pc.There.Talk.End("""{"type":"ended","why":"stopped"}""");
            Until(() => pc.Watch.State == LinkWatchState.Ended, "the watch goes on");
            foreach (Action wakes in new Action[] { () => pc.Watch.MessageArrived("{}"), pc.Player.LookNow })
            {
                int before = pc.Player.Turns;
                wakes();
                Until(() => pc.Player.Turns > before, "it sleeps on");
            }
        });

        /// <summary>The other PC's sound comes with its picture. The user turns
        /// it down, off and on again, and it ends with the watch.</summary>
        [Fact]
        public void TheOtherPcsSound_ComesWithThePicture() => OnSta(() =>
        {
            using var card = new Card();
            Sounds.MadeUpSpeaker speaker = null;
            using (var pc = new ThisPc(card.Gpu.Share, speak: (take, changed) => speaker = new Sounds.MadeUpSpeaker(take, changed)))
            {
                var tone = new Sounds.Tone(pc.There.Send);
                void Hears(float loud) => Until(() =>
                {
                    tone.Next();
                    return Volatile.Read(ref speaker) is { Gone: false } open && Math.Abs(open.Play() - loud) < 0.08f;
                }, $"the speaker does not play it at {loud}");
                Assert.Equal((true, 1.0), (pc.Player.Sound, pc.Player.Volume));
                Hears(Sounds.Tone.Loud);
                pc.Player.Volume = 0.5;
                Hears(Sounds.Tone.Loud / 2);
                pc.Player.Sound = false;
                Until(() => speaker.Gone, "the speaker is still open");
                pc.Player.Sound = true;
                Hears(Sounds.Tone.Loud / 2);
            }
            Until(() => speaker.Gone, "the speaker is still open");
        });

        /// <summary>The window closes while pictures come. The interface's thread
        /// waits for nothing, the other PC hears of it, and everything
        /// goes.</summary>
        [Fact]
        public void ClosingWhilePicturesCome_LeavesNothing() => OnSta(() =>
        {
            using var card = new Card();
            bool over = false;
            Thread sending;
            nint picture;
            ThisPc pc;
            using (pc = new ThisPc(card.Gpu.Share))
            {
                pc.See(1);
                sending = new Thread(() =>
                {
                    for (int number = 2; !Volatile.Read(ref over); Thread.Sleep(1)) pc.There.Send(number++);
                });
                sending.Start();
                Until(() => pc.Decoded.Count > 20, "no pictures come");
                picture = ((HwndHost)pc.Player.Element).Handle;
            }
            Volatile.Write(ref over, true);
            sending.Join();
            Assert.False(IsWindow(picture));
            Assert.All(pc.Decoders, d => Assert.True(d.Gone));
            Until(() => pc.Displays.All(d => d.Gone), "the display is still held");
            Until(() => pc.There.Heard.Contains("{\"type\":\"leave\"}"), "the other PC was not told");
            Assert.Null(pc.Player.Still());
            pc.Player.Dispose(); // a second time, and nothing happens
        });

        /// <summary>Somebody who watches again and again does not fill the
        /// graphics card's memory: nothing holds the device after the last
        /// time.</summary>
        [Fact]
        public void ManyTimes_LeaveNothing() => OnSta(() =>
        {
            using var card = new Card();
            int Holders()
            {
                card.Gpu.Flush();
                Marshal.AddRef(card.Gpu.Device);
                return Marshal.Release(card.Gpu.Device);
            }
            int before = 0;
            for (int time = 1; time <= 12; time++)
            {
                using (var pc = new ThisPc(card.Gpu.Share)) pc.See(time);
                if (time == 2) before = Holders();
            }
            Assert.Equal(before, Holders());
        });
    }
}
