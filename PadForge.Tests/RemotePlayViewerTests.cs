using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Tests
{
    /// <summary>
    /// What trouble on this PC costs the people who watch it. An encoder that
    /// fails or hangs is one viewer's trouble and nobody else's, every encoder
    /// is closed again, and a display that gives nothing is told to the viewer.
    /// The encoders and the display are stand-ins here, and the drawing runs on
    /// Windows' own software renderer.
    /// </summary>
    public partial class RemotePlayViewerTests
    {
        private const long Second = MediaClock.Second, Millisecond = MediaClock.Millisecond;
        private const int Long = 10_000; // ms, for what takes a few of them

        private const BindingFlags All = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private static object Get(object of, string name) => of.GetType().GetField(name, All).GetValue(of);
        private static void Set(object of, string name, object value) => of.GetType().GetField(name, All).SetValue(of, value);
        private static void Put(DisplayPictures pictures, string name, object value) => typeof(DisplayPictures).GetProperty(name).SetValue(pictures, value);
        private static void Do(DisplayPictures pictures, string name) => typeof(DisplayPictures).GetMethod(name, All).Invoke(pictures, null);

        // ─────────────────────────────────────────────
        //  On the way into the card's encoder
        // ─────────────────────────────────────────────

        private static FedPicture Picture(long number, long now) => new(number, number == 1, true, 8_000_000, now);

        /// <summary>An error out of the encoder is the reason why it cannot go
        /// on. The first one stays, since the others come of it.</summary>
        [Fact]
        public void AnErrorInsideTheEncoder_IsItsFault()
        {
            var feed = new PictureFeed(_ => throw new InvalidOperationException("ProcessInput 0x80004005"));
            feed.Give(Picture(1, Second));
            Assert.True(SpinWait.SpinUntil(() => feed.Fault != null, Long));
            feed.Fail("something later");
            Assert.Equal("ProcessInput 0x80004005", feed.Fault);
            Assert.True(feed.End(Long));
        }

        /// <summary>An encoder can ask for a picture and refuse it all the same.
        /// The same one goes in again, still a key frame when it was one, and
        /// the next one waits until the encoder asks for it.</summary>
        [Fact]
        public void ARefusedPicture_GoesInAgain()
        {
            int refusals = 3;
            var offered = new ConcurrentQueue<FedPicture>();
            var feed = new PictureFeed(picture =>
            {
                offered.Enqueue(picture);
                return refusals-- <= 0;
            });
            Assert.Equal(-1, feed.Next(Second));
            feed.Asked();
            Assert.Equal(1, feed.Next(Second));
            feed.Give(Picture(1, Second));
            Assert.True(SpinWait.SpinUntil(() => offered.Count == 4, Long));
            Assert.Equal(-1, feed.Next(Second));
            feed.Asked();
            Assert.True(SpinWait.SpinUntil(() => feed.Next(Second) == 2, Long));
            Assert.True(feed.End(Long));
            Assert.Equal(Enumerable.Repeat(Picture(1, Second), 4), offered);
            Assert.Null(feed.Fault);
        }

        /// <summary>A call into the driver that does not come back holds up
        /// nobody who hands over a picture. After half a second the encoder
        /// counts as hanging.</summary>
        [Fact]
        public void AHangingEncoder_HoldsNobodyUp()
        {
            using ManualResetEventSlim inside = new(), back = new();
            var feed = new PictureFeed(_ =>
            {
                inside.Set();
                back.Wait();
                return true;
            });
            feed.Asked();
            Assert.Equal(1, feed.Next(Second));
            feed.Give(Picture(1, Second));
            Assert.True(inside.Wait(Long));
            Assert.Equal(-1, feed.Next(Second));
            Assert.Equal(-1, feed.Next(Second + 400 * Millisecond));
            Assert.Null(feed.Fault);
            Assert.Equal(-1, feed.Next(Second + 600 * Millisecond));
            Assert.NotNull(feed.Fault);
            Assert.False(feed.End(50));
            back.Set();
            Assert.True(feed.End(Long));
        }

        /// <summary>Some encoders hand a picture over when the next one is in,
        /// and on a still screen that may take an hour. Such a one goes on. One
        /// that keeps two hangs.</summary>
        [Fact]
        public void AnEncoderMayKeepItsNewestPicture()
        {
            var feed = new PictureFeed(_ => true);
            for (int i = 0; i < 4; i++) feed.Asked();
            feed.Give(Picture(1, Second));
            Assert.Equal(2, feed.Next(3600 * Second));
            feed.Give(Picture(2, 3600 * Second));
            feed.CameOut(1);
            Assert.Equal(3, feed.Next(7200 * Second));
            Assert.Null(feed.Fault);
            feed.Give(Picture(3, 7200 * Second));
            feed.Next(7201 * Second);
            Assert.NotNull(feed.Fault);
            Assert.True(feed.End(Long));
        }

        /// <summary>An encoder may still read a picture it took long ago. The
        /// place is free again when that picture is out.</summary>
        [Fact]
        public void APlaceIsFree_WhenItsPictureIsOut()
        {
            var feed = new PictureFeed(_ => true);
            for (int i = 0; i < 4 * PictureFeed.Places; i++) feed.Asked();
            for (int number = 1; number <= PictureFeed.Places; number++)
            {
                Assert.Equal(number % PictureFeed.Places, feed.Next(Second));
                feed.Give(Picture(number, Second));
            }
            Assert.Equal(-1, feed.Next(Second));
            feed.CameOut(1);
            Assert.Equal(1, feed.Next(Second));
            Assert.True(feed.End(Long));
            Assert.True(feed.Pending);
        }

        // ─────────────────────────────────────────────
        //  Stand-ins
        // ─────────────────────────────────────────────

        /// <summary>An encoder that gives the same few bytes for every
        /// picture.</summary>
        private sealed class Coder(Maker maker, StreamGpu gpu, EncoderPlan plan, bool processor, EncodedPicture output) : IPictureEncoder
        {
            private static readonly byte[] s_whole = Convert.FromHexString("000000010910" + "000000016764002AAC2B403C0113F2E02D4040405000003E80001D4C00F1C2AA" + "0000000168EE3CB0" + "00000165B8047F8D"),
                s_part = Convert.FromHexString("00000001419A2470");
            private nint _texture = gpu.Texture(640, 360, plan.Hdr ? StreamGpu.FormatP010 : StreamGpu.FormatNv12, StreamGpu.ShaderDraws);

            public int Took, Closed, Rate;
            public bool Gone => Closed > 0 && !maker.Lingers(this);
            private readonly bool _hevc = plan.Codec == PictureCodec.Hevc;
            public bool OnProcessor => processor;
            public EncoderPlan Plan { get; init; } = plan;
            public string Fault { get; set; }
            public nint Next(long now) => _texture;
            public void SetRate(int rate) => Rate = rate;

            public void Submit(long number, bool key, bool fresh, long now)
            {
                Took++;
                if (maker.Breaks(this)) Fault = "ProcessInput 0x80004005";
                else if (key || number == 1) output(_hevc ? RemotePlayHevcTests.First : s_whole, number);
                else output(_hevc ? RemotePlayHevcTests.Second : s_part, number);
            }

            /// <summary>One more picture, from any thread.</summary>
            public void Again() => output(s_part, Took);

            public void Dispose()
            {
                Closed++;
                maker.Closes?.Invoke();
                ScreenDxgi.Release(ref _texture);
                gpu.Dispose();
            }
        }

        /// <summary>Opens the encoders of one viewer, or does not.</summary>
        private sealed class Maker
        {
            /// <summary>Each try, and whether it was for the
            /// processor's.</summary>
            public readonly ConcurrentQueue<bool> Tries = new();
            /// <summary>What each try was for.</summary>
            public readonly ConcurrentQueue<EncoderPlan> Plans = new();
            public IEnumerable<PictureCodec> Codecs => Plans.Select(plan => plan.Codec);
            public readonly ConcurrentQueue<Coder> Made = new();
            public readonly List<RemotePlayEnd> Told = new();
            /// <summary>Holds up whoever opens one.</summary>
            public readonly ManualResetEventSlim Go = new(true);
            /// <summary>Why one for H.264 does not open, or null. True is the
            /// processor's.</summary>
            public Func<bool, Exception> Refuses = _ => null;
            /// <summary>The same for HEVC, which only the card has.</summary>
            public Func<EncoderPlan, Exception> NoHevc = _ => null;
            /// <summary>The same for either codec, by what the encoder would be
            /// for.</summary>
            public Func<EncoderPlan, Exception> Minds = _ => null;
            public Func<Coder, bool> Breaks = _ => false;
            /// <summary>Whether one that was let go of has not closed yet, so the
            /// card still counts it.</summary>
            public Func<Coder, bool> Lingers = _ => false;
            public Action Closes;
            public (int Width, int Height)? Size;

            /// <summary>The newest one that got a picture, or null.</summary>
            public Coder Shows => Made.LastOrDefault() is { Took: > 0 } last ? last : null;

            /// <summary>The width that each try was for.</summary>
            public IEnumerable<int> Widths => Plans.Select(plan => plan.Width);

            /// <summary>And the pictures a second.</summary>
            public IEnumerable<int> Rates => Plans.Select(plan => plan.Fps);

            /// <summary>The card has room for so many of them.</summary>
            public void HasRoomFor(int encoders)
                => NoHevc = _ => Made.Count(coder => !coder.Gone) >= encoders ? new InvalidOperationException("SetOutputType 0xC00D6D76") : null;

            public IPictureEncoder Open(StreamGpu gpu, EncoderPlan plan, int rate, bool processor, EncodedPicture output)
            {
                Plans.Enqueue(plan);
                Tries.Enqueue(processor);
                Go.Wait();
                if ((Minds(plan) ?? (plan.Codec == PictureCodec.Hevc ? NoHevc(plan) : Refuses(processor))) is { } why)
                {
                    gpu.Dispose();
                    throw why;
                }
                var made = new Coder(this, gpu, Size is { } s ? plan with { Width = s.Width, Height = s.Height } : plan, processor, output);
                Made.Enqueue(made);
                return made;
            }
        }

        /// <summary>Takes what goes to a viewer.</summary>
        private sealed class Packets : IRtpPath
        {
            public readonly ConcurrentQueue<byte[]> Rtp = new();
            public int MaxPacket => 1200;
            public int Keeps { get; init; }
            public void SendRtp(byte[] packet, int length) => Rtp.Enqueue(packet[..length]);
            public void SendRtcp(byte[] packet, int length) { }
        }

        /// <summary>A display that shows one picture and stands still from then
        /// on.</summary>
        private sealed class Still : IDisplayCapture
        {
            private nint _picture;
            public int Closed;
            public Exception AtClose;
            public ScreenGrabResult Then = ScreenGrabResult.NoChange;

            /// <param name="reader">The device that reads it, or null for a
            /// display that gives nothing.</param>
            public Still(StreamGpu reader)
                => _picture = reader?.Texture(640, 360, ScreenDxgi.FORMAT_B8G8R8A8_UNORM, StreamGpu.ShaderReads, pixels: new uint[640 * 360]) ?? 0;

            public ScreenGrabResult Look(int millis, DisplayPictures pictures)
            {
                if (_picture == 0)
                {
                    Thread.Sleep(millis);
                    return Then;
                }
                pictures.Keep(_picture, 1, 0);
                pictures.Time = MediaClock.Now;
                ScreenDxgi.Release(ref _picture);
                return ScreenGrabResult.Frame;
            }

            public void Dispose()
            {
                ScreenDxgi.Release(ref _picture);
                Closed++;
                if (AtClose != null) throw AtClose;
            }
        }

        /// <summary>A COM object with only the calls a test gives it, each at its
        /// slot, and with a count of whoever holds it.</summary>
        internal sealed class MadeUpCom : IDisposable
        {
            public delegate uint Counts(nint self);
            public delegate int Message(nint self, uint message, nint more);
            public delegate int SetType(nint self, uint stream, nint type, uint flags);
            public delegate int AvailableType(nint self, uint stream, uint index, out nint type);
            public delegate int Output(nint self, uint flags, uint count, ref MftOutput output, out uint status);
            public delegate int CurrentType(nint self, uint stream, out nint type);
            /// <summary>The value is a VARIANT, with its type at 0 and its number
            /// at 8.</summary>
            public delegate int SetValue(nint self, in Guid property, nint value);
            public delegate int GetText(nint self, in Guid key, out nint text, out uint length);
            public delegate int SetBytes(nint self, in Guid key, byte[] bytes, uint length);
            public delegate int GetNumber(nint self, in Guid key, out uint value);

            private const int Slots = 32;
            private readonly List<Delegate> _calls = new();
            public readonly nint At = Marshal.AllocHGlobal((Slots + 1) * nint.Size);
            public int Held = 1;

            public MadeUpCom()
            {
                Marshal.WriteIntPtr(At, At + nint.Size);
                Has(1, (Counts)(_ => (uint)++Held));
                Has(2, (Counts)(_ => (uint)--Held));
            }

            public void Has(int slot, Delegate call)
            {
                _calls.Add(call);
                Marshal.WriteIntPtr(At + (slot + 1) * nint.Size, Marshal.GetFunctionPointerForDelegate(call));
            }

            public void Dispose() => Marshal.FreeHGlobal(At);
        }

        /// <summary>One display and its thread, which the test turns by
        /// hand.</summary>
        private sealed class Rig : IDisposable
        {
            private static readonly Func<DisplayStream, DisplayPictures, bool> s_turn =
                typeof(DisplayStream).GetMethod("Turn", All).CreateDelegate<Func<DisplayStream, DisplayPictures, bool>>();
            private readonly DisplayStream _stream = new("");
            private readonly List<MediaSender> _senders = new();
            public DisplayPictures Pictures { get; private set; } = new("");

            public Rig()
            {
                Set(_stream, "_awake", true); // so nothing is sent to wake the PC's display
                Move();
            }

            public Still Screen
            {
                get => (Still)Get(Pictures, "_capture");
                set => Set(Pictures, "_capture", value);
            }

            /// <summary>Gives the display another device, as after a driver's end.
            /// The number names its graphics card.</summary>
            public void Move(long card = 0)
            {
                Do(Pictures, "Drop");
                StreamGpu gpu = RemotePlayPictureTests.Card.Renderer(), reader = RemotePlayPictureTests.Card.Renderer();
                Set(gpu, "<Luid>k__BackingField", card);
                Put(Pictures, "Gpu", gpu);
                Put(Pictures, "Work", new PictureWork(gpu.Device, gpu.Context));
                Set(Pictures, "_reader", reader);
                Screen = new Still(reader);
            }

            /// <summary>The same, because the work on the former device hung the
            /// card.</summary>
            public void Hang(long card = 0)
            {
                var former = Pictures.Gpu;
                Move(card);
                Set(former, "<Hung>k__BackingField", true);
            }

            /// <summary>What the display's thread does when its device breaks: it
            /// lets go of everything and makes it anew.</summary>
            public void StartOver()
            {
                foreach (var viewer in Viewers) viewer.Let(Pictures);
                Pictures.Dispose();
                Pictures = new("");
                Move();
            }

            public List<StreamViewer> Viewers => (List<StreamViewer>)Get(_stream, "_viewers");

            /// <summary>The display is a wide one, and the viewer takes all of it
            /// in the best quality.</summary>
            public void Widen(StreamViewer viewer)
            {
                Set(Pictures, "_width", 5120u);
                Set(Pictures, "_height", 1440u);
                viewer.Wish = new StreamWish(RemotePlayQuality.Best, 7680, 4320, 60, 1) { Hevc = new LinkCodec(PictureCodec.Hevc, 8192, 4352) };
            }

            /// <param name="hevc">Whether the viewer decodes HEVC.</param>
            public StreamViewer Watch(Maker maker, bool hevc = false, IRtpPath path = null)
            {
                var plan = new MediaPlan { Video = 96, Hevc = hevc ? 99 : -1, VideoExtensions = new RtpExtensions(1, 0, 0, null) };
                var sender = new MediaSender(path ?? new RemotePlayPictureTests.NoPath(), plan, new RateControl(8_000_000, 8_000_000));
                _senders.Add(sender);
                var wish = new StreamWish(RemotePlayQuality.Balanced, 640, 360, 60, 1) { Hevc = hevc ? new LinkCodec(PictureCodec.Hevc, 4096, 2176) : null };
                var viewer = new StreamViewer(sender, "640c", wish, maker.Open) { Failed = maker.Told.Add };
                viewer.Connected();
                Viewers.Add(viewer);
                return viewer;
            }

            public bool Turn() => s_turn(_stream, Pictures);

            /// <summary>Turns until that is so, for ten seconds at
            /// most.</summary>
            public void Until(Func<bool> so)
            {
                for (long end = MediaClock.Now + 10 * Second; !so();)
                {
                    Assert.True(MediaClock.Now < end);
                    Turn();
                }
            }

            /// <summary>The viewer has all there is to see.</summary>
            public bool Rests(StreamViewer viewer) => viewer.Need((long)Get(_stream, "_change")) == long.MaxValue;

            public void Dispose()
            {
                foreach (var viewer in Viewers) viewer.LetAll(Pictures);
                Pictures.Dispose();
                foreach (var sender in _senders) sender.Dispose();
            }
        }

        // ─────────────────────────────────────────────
        //  Its size
        // ─────────────────────────────────────────────

        /// <summary>A viewer that asks for less gets smaller pictures, fewer of
        /// them, and fewer bits. More room than the display fills changes
        /// nothing, so the encoder stays.</summary>
        [Fact]
        public void LessRoom_IsASmallerPictureWithFewerBits()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            var rate = ((MediaSender)Get(viewer, "_sender")).Rate;
            rig.Until(() => maker.Shows != null);
            Assert.Equal(new EncoderPlan(640, 360, 60, 2_764_800, "640c"), maker.Shows.Plan);
            Assert.InRange(rate.Target, 2_700_000, 2_764_800);

            viewer.Wish = viewer.Wish with { Long = 2532, Short = 1170 };
            rig.Until(() => rig.Rests(viewer));
            Assert.Single(maker.Tries);
            viewer.Wish = viewer.Wish with { Long = 600, Short = 300, Fps = 50 };
            rig.Until(() => maker.Made.Count == 2 && maker.Shows != null);
            Assert.Equal(new EncoderPlan(532, 300, 50, 1_596_000, "640c"), maker.Shows.Plan);
            Assert.InRange(rate.Target, 1_500_000, 1_596_000);
        }

        /// <summary>On a line of 8 Mbit/s a game at 30 pictures a second keeps
        /// its 1080 lines, also for a viewer that takes 120. A game at 120 gets
        /// 720 there. What counts is how often the display draws something new, so
        /// one at 30 keeps them on 3 Mbit/s too. HEVC needs fewer bits, so it keeps
        /// its lines on a line where H.264 loses them.</summary>
        [Theory]
        [InlineData(PictureCodec.H264, 30, 8_000_000, 1080)]
        [InlineData(PictureCodec.H264, 24, 6_000_000, 1080)]
        [InlineData(PictureCodec.H264, 60, 8_000_000, 1080)]
        [InlineData(PictureCodec.H264, 120, 8_000_000, 720)]
        [InlineData(PictureCodec.H264, 60, 5_000_000, 1080)]                          // a tenth too little is borne
        [InlineData(PictureCodec.H264, 60, 4_000_000, 720)]
        [InlineData(PictureCodec.Hevc, 60, 4_000_000, 1080)]
        [InlineData(PictureCodec.H264, 30, 3_000_000, 1080)]
        public void TheLines_GoByThePicturesThatCome(PictureCodec codec, int often, int line, int lines)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: codec == PictureCodec.Hevc);
            viewer.Wish = new StreamWish(RemotePlayQuality.Best, 1920, 1080, 120, 1) { Hevc = viewer.Wish.Hevc };
            rig.Until(() => maker.Shows != null);
            Set(rig.Pictures, "_width", 1920u);
            Set(rig.Pictures, "_height", 1080u);
            var rate = (PictureRate)Get(Get(viewer, "_encoding"), "Rate");
            ((MediaSender)Get(viewer, "_sender")).Rate.SetMost(line);
            var plan = typeof(StreamViewer).GetMethod("Plan", All).CreateDelegate<Func<DisplayPictures, StreamWish, bool, long, EncoderPlan>>(viewer);

            EncoderPlan now = null;
            long time = MediaClock.Now + Second;
            for (int i = 0; i < 10 * often; i++, time += Second / often)
            {
                rate.CameOut(line / often, line / often, time);
                rig.Pictures.Motion.Drew(1, 1, time);
                now = plan(rig.Pictures, viewer.Wish, false, time);
            }
            Assert.Equal((codec, 120, lines), (now.Codec, now.Fps, now.Height));
        }

        /// <summary>Over a far way the next picture waits until the first one has
        /// told what the way carries. A thin line then gets the lines it has enough
        /// for, and any other one keeps them all.</summary>
        /// <param name="mbit">What the way carries.</param>
        [Theory]
        [InlineData(100, 360)]
        [InlineData(0.3, 240)]
        public void OverAFarWay_TheFirstPictureTellsOfTheRest(double mbit, int lines)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            var way = ((MediaSender)Get(viewer, "_sender")).Rate;
            way.Expect(200 * Millisecond);
            rig.Until(() => maker.Shows != null);
            var first = maker.Shows;
            viewer.WantWhole();
            for (long end = MediaClock.Now + 300 * Millisecond; MediaClock.Now < end;) rig.Turn();
            Assert.Equal((360, 1), (first.Plan.Height, first.Took));

            var came = new List<PacketArrival>();
            long now = MediaClock.Now;
            for (ushort i = 0; i < 12; i++)
            {
                way.OnSent((ushort)(5000 + i), 1200, false, now);
                came.Add(new((ushort)(5000 + i), true, (uint)((now + (long)((100 + i * 1258 * 8 / (mbit * 1000)) * Millisecond)) / 2500)));
            }
            way.OnArrivals(came, now + 200 * Millisecond);
            rig.Until(() => maker.Shows is { } shows && shows.Plan.Height == lines && (shows != first || shows.Took > 1));
        }

        // ─────────────────────────────────────────────
        //  When its pictures were on the screen
        // ─────────────────────────────────────────────

        /// <summary>A device that picks another display gets another viewer on
        /// the same connection, where the time of its pictures must not go back.
        /// The former viewer's last picture may be newer than the last change on
        /// this display. So the first picture counts from now, and each one after
        /// it from the moment its change was on the screen.</summary>
        [Fact]
        public void AViewersFirstPicture_CountsFromNow()
        {
            using var rig = new Rig();
            var viewer = rig.Watch(new Maker());
            long Given() => Get(viewer, "_encoding") is { } encoding ? (long)Get(encoding, "LastGiven") : 0;
            long Time() => (long)Get(viewer, "_lastTime");
            rig.Until(() =>
            {
                rig.Pictures.Time = MediaClock.Now - 50 * Millisecond;
                return Given() != 0;
            });
            Assert.Equal(Given(), Time());
            rig.Until(() =>
            {
                rig.Pictures.Time = MediaClock.Now - 50 * Millisecond;
                viewer.WantWhole();
                return Time() <= Given() - 50 * Millisecond;
            });
        }

        // ─────────────────────────────────────────────
        //  HEVC, and H.264 where it does not work
        // ─────────────────────────────────────────────

        /// <summary>A viewer that decodes HEVC gets it from the card, no larger
        /// than it decodes. The packets have HEVC's type. A key picture says that
        /// no picture overtakes another, and names the colors.</summary>
        [Fact]
        public void AViewerThatDecodesHevc_GetsIt()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var packets = new Packets();
            var viewer = rig.Watch(maker, hevc: true, packets);
            rig.Until(() => maker.Shows != null);
            Assert.Equal(new EncoderPlan(640, 360, 60, 2_764_800, "640c", PictureCodec.Hevc), maker.Shows.Plan);
            Assert.False(Assert.Single(maker.Tries));

            ((MediaSender)Get(viewer, "_sender")).Pump(MediaClock.Now);
            Assert.True(packets.Rtp.TryDequeue(out var packet));
            Assert.Equal(99, packet[1] & 127);
            byte[] said = HevcHeaders.Complete(RemotePlayHevcTests.First).ToArray();
            Assert.NotEqual(RemotePlayHevcTests.First, said);
            var payloads = new List<byte[]>();
            RtpH265.Split(said, 1000, (payload, _) => payloads.Add(payload.ToArray()));
            Assert.Equal(Assert.Single(payloads), packet[(12 + new RtpExtensions(1, 0, 0, null).Length)..]);

            viewer.Wish = viewer.Wish with { Hevc = new LinkCodec(PictureCodec.Hevc, 320, 180) };
            rig.Until(() => maker.Shows is { Plan.Width: 320 });
            Assert.Equal((180, PictureCodec.Hevc), (maker.Shows.Plan.Height, maker.Shows.Plan.Codec));
        }

        /// <summary>HEVC does not open, because the card has none, or no room just
        /// now. A card that has none is asked once, and a full one three times, as
        /// for H.264. Then the viewer has H.264 from the card. A full one is asked
        /// again after a minute, and after two when it still has no room. The
        /// viewer keeps its H.264 meanwhile, and goes over to HEVC when it
        /// opens.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void HevcThatDoesNotOpen_IsLeftForH264(bool none)
        {
            using var rig = new Rig();
            bool opens = false;
            var maker = new Maker
            {
                NoHevc = _ => opens ? null : none ? new NotSupportedException("no encoder for HEVC on this graphics card") : new InvalidOperationException("SetOutputType 0xC00D6D76"),
            };
            var viewer = rig.Watch(maker, hevc: true);
            rig.Until(() => maker.Shows != null);
            Assert.Equal(Enumerable.Repeat(PictureCodec.Hevc, none ? 1 : 3).Append(PictureCodec.H264), maker.Codecs);
            Assert.All(maker.Tries, processor => Assert.False(processor));
            Assert.Empty((Queue<long>)Get(viewer, "_troubles"));
            object left = Get(viewer, "_hevcLeft");
            long Away() => (long)Get(left, "Until") - MediaClock.Now;
            if (none)
            {
                Assert.Equal(long.MaxValue, Get(left, "Until"));
                return;
            }
            Assert.InRange(Away(), StreamViewer.FirstAway - 20 * Second, StreamViewer.FirstAway);
            var h264 = maker.Shows;
            Set(left, "Until", 0L);
            rig.Until(() => Away() > 0);
            Assert.InRange(Away(), 2 * StreamViewer.FirstAway - 20 * Second, 2 * StreamViewer.FirstAway);
            Assert.Equal((5, 0), (maker.Tries.Count, h264.Closed));
            opens = true;
            Set(left, "Until", 0L);
            rig.Until(() => maker.Shows is { Plan.Codec: PictureCodec.Hevc });
            Assert.Equal(1, h264.Closed);
        }

        /// <summary>One for HEVC opens and fails at its work. The viewer goes on in
        /// H.264 from the same card at once and hears nothing of it. HEVC gets
        /// another try after a minute, and after two when it fails again. The third
        /// time is the last on that card, also with another device. Another card is
        /// tried.</summary>
        [Fact]
        public void HevcThatFails_IsLeftForH264()
        {
            using var rig = new Rig();
            var maker = new Maker { Breaks = coder => coder.Plan.Codec == PictureCodec.Hevc };
            var viewer = rig.Watch(maker, hevc: true);
            object left = Get(viewer, "_hevcLeft");
            for (int time = 1; time <= 3; time++)
            {
                Set(left, "Until", 0L);
                rig.Until(() => maker.Made.Count == 2 * time && maker.Shows is { Plan.Codec: PictureCodec.H264 });
                long until = (long)Get(left, "Until");
                if (time == 3) Assert.Equal(long.MaxValue, until);
                else Assert.InRange(until - MediaClock.Now, time * StreamViewer.FirstAway - 20 * Second, time * StreamViewer.FirstAway);
            }
            Assert.Equal(Enumerable.Range(0, 6).Select(i => i % 2 == 0 ? PictureCodec.Hevc : PictureCodec.H264), maker.Codecs);
            Assert.All(maker.Tries, processor => Assert.False(processor));
            Assert.Equal(new[] { 1, 1, 1, 1, 1, 0 }, maker.Made.Select(coder => coder.Closed));
            Assert.Empty((Queue<long>)Get(viewer, "_troubles"));
            Assert.Empty(maker.Told);

            maker.Breaks = _ => false;
            rig.Move();
            rig.Until(() => maker.Made.Count == 7 && maker.Shows != null);
            Assert.Equal(PictureCodec.H264, maker.Shows.Plan.Codec);
            rig.Move(1);
            rig.Until(() => maker.Shows is { Plan.Codec: PictureCodec.Hevc });
        }

        /// <summary>HEVC did not open twice, and the one that did open fails while
        /// another one is being opened. The viewer goes on in H.264, also when that
        /// one is refused, because the troubles that HEVC had are over with
        /// it.</summary>
        [Fact]
        public void TheTroublesOfHevc_DoNotCountForH264()
        {
            using var rig = new Rig();
            var maker = new Maker();
            maker.NoHevc = _ => maker.Tries.Count is 1 or 2 or 4 ? new InvalidOperationException("SetOutputType 0xC00D6D76") : null;
            var viewer = rig.Watch(maker, hevc: true);
            rig.Until(() => maker.Shows != null);
            maker.Go.Reset();
            viewer.Wish = viewer.Wish with { Long = 600, Short = 300 };
            rig.Until(() => maker.Tries.Count == 4);
            maker.Shows.Fault = "ProcessInput 0x80004005";
            rig.Turn();
            maker.Go.Set();
            rig.Until(() => viewer.Ended || maker.Shows is { Plan.Codec: PictureCodec.H264 });
            Assert.Empty(maker.Told);
            Assert.Equal(Enumerable.Repeat(PictureCodec.Hevc, 4).Append(PictureCodec.H264), maker.Codecs);
        }

        /// <summary>One for HEVC hangs the card, which costs the device. The viewer
        /// goes on in H.264 on the next device of that card. HEVC gets its tries
        /// later, like one that fails, and the third time is the last. A device
        /// that ends for another reason says nothing about HEVC.</summary>
        [Fact]
        public void HevcThatHangsTheCard_IsLeftForH264()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: true);
            object left = Get(viewer, "_hevcLeft");
            rig.Until(() => maker.Shows != null);
            rig.Move();
            rig.Until(() => maker.Made.Count == 2 && maker.Shows is { Plan.Codec: PictureCodec.Hevc });
            for (int time = 1; time <= 3; time++)
            {
                rig.Hang();
                rig.Until(() => maker.Shows is { Plan.Codec: PictureCodec.H264 });
                long until = (long)Get(left, "Until");
                if (time == 3)
                {
                    Assert.Equal(long.MaxValue, until);
                    break;
                }
                Assert.InRange(until - MediaClock.Now, time * StreamViewer.FirstAway - 20 * Second, time * StreamViewer.FirstAway);
                Set(left, "Until", 0L);
                rig.Until(() => maker.Shows is { Plan.Codec: PictureCodec.Hevc });
            }
            Assert.Empty((Queue<long>)Get(viewer, "_troubles"));
            Assert.Empty(maker.Told);
        }

        /// <summary>The card hung while one for HEVC worked, or while one was being
        /// opened, or both. That is one failure of HEVC's in each case. It is so too
        /// when one for H.264 works and HEVC gets its next try beside
        /// it.</summary>
        [Theory]
        [InlineData(PictureCodec.Hevc, false)]
        [InlineData(null, true)]
        [InlineData(PictureCodec.Hevc, true)]
        [InlineData(PictureCodec.H264, true)]
        public void AHangOfTheCard_CountsOnce(PictureCodec? works, bool opens)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: true);
            var both = viewer.Wish;
            if (works == PictureCodec.H264) viewer.Wish = both with { Hevc = null };
            if (works != null) rig.Until(() => maker.Shows != null);
            if (opens)
            {
                maker.Go.Reset();
                viewer.Wish = both with { Long = 600, Short = 300 };
                int tries = maker.Tries.Count;
                rig.Until(() => maker.Tries.Count == tries + 1);
            }
            rig.Hang();
            rig.Turn();
            maker.Go.Set();
            int all = works != null && opens ? 3 : 2;
            rig.Until(() => maker.Made.Count == all && maker.Shows is { Plan.Codec: PictureCodec.H264 });
            Assert.Equal(all, maker.Tries.Count);
            long away = (long)Get(Get(viewer, "_hevcLeft"), "Until") - MediaClock.Now;
            Assert.InRange(away, StreamViewer.FirstAway - 20 * Second, StreamViewer.FirstAway);
            Assert.Empty((Queue<long>)Get(viewer, "_troubles"));
        }

        /// <summary>The card has room for one encoder, and another size needs a
        /// new one. The viewer's own goes first then. The card counts it until it
        /// has closed, and the next try waits for that, a second at most. It is for
        /// the whole picture again, also of a wide display, because the card was
        /// only full.</summary>
        [Theory]
        [InlineData(false, new[] { 640, 532, 532 })]
        [InlineData(true, new[] { 640, 5120, 4096, 5120 })]
        public void AnotherSizeOnAFullCard_StaysHevc(bool wide, int[] widths)
        {
            using var rig = new Rig();
            var maker = new Maker { Lingers = _ => true };
            maker.HasRoomFor(1);
            var viewer = rig.Watch(maker, hevc: true);
            rig.Until(() => maker.Shows != null);
            var first = maker.Shows;
            long before = MediaClock.Now;
            if (wide) rig.Widen(viewer);
            else viewer.Wish = viewer.Wish with { Long = 600, Short = 300 };
            rig.Until(() => first.Closed == 1);
            Assert.InRange((long)Get(viewer, "_openAt"), before + Second, MediaClock.Now + Second);

            foreach (string wait in new[] { "_closeBy", "_openAt" }) Set(viewer, wait, long.MaxValue);
            for (int i = 0; i < 5; i++) rig.Turn();
            Assert.Equal(widths.Length - 1, maker.Tries.Count);
            maker.Lingers = _ => false;
            rig.Until(() => maker.Made.Count == 2 && maker.Shows != null);
            Assert.Equal(widths, maker.Widths);
            Assert.All(maker.Codecs, codec => Assert.Equal(PictureCodec.Hevc, codec));
            Assert.Equal(new[] { 1, 0 }, maker.Made.Select(coder => coder.Closed));
        }

        /// <summary>An encoder of the card's fails at its work and closes at once. A
        /// card that is busy for a moment fails at the next one too. So that one
        /// waits for 100 ms all the same, and for 200 after another
        /// failure.</summary>
        [Fact]
        public void AfterAFault_TheNextEncoderWaitsAMoment()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            for (int time = 1; time <= 2; time++)
            {
                rig.Until(() => maker.Made.Count == time && maker.Shows != null);
                var failed = maker.Shows;
                long before = MediaClock.Now, wait = time * 100 * Millisecond;
                failed.Fault = "ProcessInput 0x80004005";
                rig.Until(() => failed.Closed == 1);
                rig.Turn();
                Assert.InRange((long)Get(viewer, "_openAt"), before + wait, MediaClock.Now + wait);
            }
        }

        /// <summary>The card has room for one encoder, and the former one takes
        /// longer to close than the viewer waits for it. A refusal meanwhile counts,
        /// but not against the size of the picture.</summary>
        [Fact]
        public void ARefusalWhileTheFormerOneCloses_SaysNothingAboutTheSize()
        {
            using var rig = new Rig();
            var maker = new Maker { Lingers = _ => true };
            maker.HasRoomFor(1);
            var viewer = rig.Watch(maker, hevc: true);
            rig.Until(() => maker.Shows != null);
            var first = maker.Shows;
            rig.Widen(viewer);
            rig.Until(() => first.Closed == 1);
            foreach (string wait in new[] { "_closeBy", "_openAt" }) Set(viewer, wait, 0L);
            rig.Until(() => ((Queue<long>)Get(viewer, "_troubles")).Count == 2);
            maker.Lingers = _ => false;
            rig.Until(() => maker.Made.Count == 2 && maker.Shows != null);
            Assert.Equal(new[] { 640, 5120, 4096, 5120, 5120 }, maker.Widths);
            Assert.All(maker.Codecs, codec => Assert.Equal(PictureCodec.Hevc, codec));
        }

        /// <summary>The card has room for two encoders, and the viewer's size changes
        /// twice in a row. The third one finds the card full, because the first has
        /// not closed yet.</summary>
        private static (Maker Maker, StreamViewer Viewer) OnAFullCard(Rig rig)
        {
            var maker = new Maker { Lingers = _ => true };
            maker.HasRoomFor(2);
            var viewer = rig.Watch(maker, hevc: true);
            rig.Until(() => maker.Shows != null);
            viewer.Wish = viewer.Wish with { Long = 600, Short = 300 };
            rig.Until(() => maker.Made.Count == 2 && maker.Shows != null);
            Set(viewer, "_closeBy", long.MaxValue);
            viewer.Wish = viewer.Wish with { Long = 500, Short = 250 };
            rig.Until(() => maker.Tries.Count == 3 && Get(viewer, "_opening") == null);
            return (maker, viewer);
        }

        /// <summary>The second one shows the picture until the first has
        /// closed.</summary>
        [Fact]
        public void AnotherSizeWhileTheFormerOneCloses_KeepsThePresentOne()
        {
            using var rig = new Rig();
            var (maker, viewer) = OnAFullCard(rig);
            var present = maker.Shows;
            for (int i = 0; i < 5; i++) rig.Turn();
            Assert.Equal((0, 3), (present.Closed, maker.Tries.Count));
            Assert.Empty((Queue<long>)Get(viewer, "_troubles"));

            maker.Lingers = _ => false;
            rig.Until(() => maker.Made.Count == 3 && maker.Shows != null);
            Assert.Equal((1, 4), (present.Closed, maker.Tries.Count));
        }

        /// <summary>The second one fails at its work before the first has closed. The
        /// viewer gets H.264 at once, as after every fault of HEVC's, and waits for
        /// nobody's end.</summary>
        [Fact]
        public void AFaultWhileTheFormerOneCloses_GetsH264AtOnce()
        {
            using var rig = new Rig();
            var (maker, viewer) = OnAFullCard(rig);
            var present = maker.Shows;
            present.Fault = "ProcessInput 0x80004005";
            rig.Until(() => present.Closed == 1);
            Assert.NotNull(Get(viewer, "_opening"));
            rig.Until(() => maker.Shows is { Plan.Codec: PictureCodec.H264 });
            Assert.Empty(maker.Told);
        }

        /// <summary>A wide display in the best quality, and a card that refuses so
        /// large a picture in HEVC. An older card's encoder ends at 4096 by 2176, so
        /// that is tried at once. When the card refuses that as well, it was only
        /// full. It gets a moment, and is asked for the whole picture
        /// again.</summary>
        [Theory]
        [InlineData(true, new[] { 640, 5120, 4096, 4096 })]
        [InlineData(false, new[] { 640, 5120, 4096, 5120, 5120 })]
        public void ASizeTheCardRefuses_IsTriedSmallerInHevc(bool ends, int[] widths)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: true);
            rig.Until(() => maker.Shows != null);
            int refusals = 2;
            maker.NoHevc = plan => (ends ? plan.Width > 4096 : refusals-- > 0) ? new InvalidOperationException("SetOutputType 0xC00D36B4") : null;
            rig.Widen(viewer);
            rig.Until(() => maker.Made.Count == 2 && maker.Shows != null);
            Assert.Equal(widths[^1] * 1440 / 5120, maker.Shows.Plan.Height);
            viewer.Wish = viewer.Wish with { Fps = 50 };
            rig.Until(() => maker.Made.Count == 3 && maker.Shows != null);
            Assert.Equal(widths, maker.Widths);
            Assert.All(maker.Codecs, codec => Assert.Equal(PictureCodec.Hevc, codec));
        }

        /// <summary>The card refused a large picture in HEVC and took a smaller one.
        /// It may only have had no room at that moment, so it is asked for the whole
        /// picture again after a minute, and after two when it refuses it again. The
        /// viewer keeps the smaller one meanwhile.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ASizeThatWasRefused_IsAskedForAgain(bool older)
        {
            using var rig = new Rig();
            var maker = new Maker { NoHevc = plan => plan.Width > 4096 ? new InvalidOperationException("SetOutputType 0xC00D36B4") : null };
            var viewer = rig.Watch(maker, hevc: true);
            rig.Until(() => maker.Shows != null);
            rig.Widen(viewer);
            rig.Until(() => maker.Shows is { Plan.Width: 4096 });
            var small = maker.Shows;
            object left = Get(viewer, "_largeLeft");
            long Away() => (long)Get(left, "Until") - MediaClock.Now;
            if (older)
            {
                Assert.InRange(Away(), StreamViewer.FirstAway - 20 * Second, StreamViewer.FirstAway);
                Set(left, "Until", 0L);
                rig.Until(() => Away() > 0);
                Assert.InRange(Away(), 2 * StreamViewer.FirstAway - 20 * Second, 2 * StreamViewer.FirstAway);
                rig.Turn();
                Assert.Equal((0, 4), (small.Closed, maker.Tries.Count));
                Assert.Empty((Queue<long>)Get(viewer, "_troubles"));
                return;
            }
            maker.NoHevc = _ => null;
            Set(left, "Until", 0L);
            rig.Until(() => maker.Shows is { Plan.Width: 5120 });
            Assert.Equal(new[] { 640, 5120, 4096, 5120 }, maker.Widths);
            Assert.Equal(1, small.Closed);
        }

        /// <summary>The card refused a large picture in HEVC, and the display has
        /// another device since. The same card is not asked for it again before its
        /// time. Another one is asked at once.</summary>
        [Theory]
        [InlineData(0, 4096)]
        [InlineData(1, 5120)]
        public void ASizeThatWasRefused_IsTheCardsAlone(long card, int width)
        {
            using var rig = new Rig();
            var maker = new Maker { NoHevc = plan => plan.Width > 4096 ? new InvalidOperationException("SetOutputType 0xC00D36B4") : null };
            var viewer = rig.Watch(maker, hevc: true);
            rig.Until(() => maker.Shows != null);
            rig.Widen(viewer);
            rig.Until(() => maker.Shows is { Plan.Width: 4096 });
            maker.NoHevc = _ => null;
            rig.Move(card);
            rig.Until(() => maker.Shows is { Plan.Width: 640 });
            rig.Widen(viewer);
            rig.Until(() => maker.Shows is { Plan.Width: > 640 });
            Assert.Equal(width, maker.Shows.Plan.Width);
        }

        /// <summary>A viewer whose screen shows more than 120 pictures a second
        /// gets them in the best quality and in the quickest one. The balanced one
        /// ends at 60.</summary>
        [Theory]
        [InlineData(RemotePlayQuality.Best, 240, 240)]
        [InlineData(RemotePlayQuality.Fastest, 165, 165)]
        [InlineData(RemotePlayQuality.Balanced, 240, 60)]
        public void AQuickScreen_GetsItsPictures(RemotePlayQuality quality, int asked, int given)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            viewer.Wish = viewer.Wish with { Quality = quality, Fps = asked };
            rig.Until(() => maker.Shows != null);
            Assert.Equal(given, maker.Shows.Plan.Fps);
        }

        /// <summary>A PC whose display shows 60 pictures a second has no more to
        /// give. A viewer that shows more of them has the bits that 120 would have,
        /// so each picture has more. A display that does not say its rate sets no
        /// limit.</summary>
        /// <param name="asked">Pictures a second that the viewer shows.</param>
        /// <param name="bitsFor">So many of them its bits are for.</param>
        [Theory]
        [InlineData(RemotePlayQuality.Best, 240, 60, 60, 120)]
        [InlineData(RemotePlayQuality.Best, 240, 144, 144, 144)]
        [InlineData(RemotePlayQuality.Best, 240, 360, 240, 240)]
        [InlineData(RemotePlayQuality.Best, 240, 0, 240, 240)]
        [InlineData(RemotePlayQuality.Best, 60, 60, 60, 60)]
        [InlineData(RemotePlayQuality.Fastest, 120, 60, 60, 120)]
        [InlineData(RemotePlayQuality.Balanced, 120, 30, 30, 60)]
        public void NobodyGetsMorePictures_ThanThePcsDisplayShows(RemotePlayQuality quality, int asked, int shows, int given, int bitsFor)
        {
            using var rig = new Rig();
            Put(rig.Pictures, "Rate", shows);
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            viewer.Wish = viewer.Wish with { Quality = quality, Fps = asked };
            rig.Until(() => maker.Shows != null);
            Assert.Equal((given, QualityLimits.Of(quality).RateOf((640, 360), bitsFor)), (maker.Shows.Plan.Fps, maker.Shows.Plan.MostRate));
        }

        /// <summary>The numbers that were picked by hand are the encoder's, as far as
        /// the PC's display and the viewer's decoder go.</summary>
        [Theory]
        [InlineData(240, 15, 300, 0, 426, 240, 15, 300_000)]
        [InlineData(180, 480, 400_000, 0, 320, 180, 480, 400_000_000)]
        [InlineData(8640, 1000, 1_000_000, 0, 640, 360, 500, 1_000_000_000)]
        [InlineData(0, 0, 100, 0, 640, 360, 240, 100_000)]
        [InlineData(0, 480, 300_000, 200_000_000, 640, 360, 480, 200_000_000)]
        public void APictureMadeByHand_IsMadeSo(int lines, int frames, int kbit, int decodes, int width, int height, int fps, int bits)
        {
            using var rig = new Rig();
            Put(rig.Pictures, "Rate", 500);
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            viewer.Wish = StreamWish.Of(new RemotePlayView { Custom = true, Lines = lines, Frames = frames, Kbit = kbit },
                new LinkStreamWish(0, 1920, 1080, 240) { Codecs = [new LinkCodec(PictureCodec.H264, 4096, 2304) { Bits = decodes }] }, true);
            rig.Until(() => maker.Shows != null);
            var plan = maker.Shows.Plan;
            Assert.Equal((width, height, fps, bits), (plan.Width, plan.Height, plan.Fps, plan.MostRate));
        }

        /// <summary>Without an encoder in the card the processor makes up to 60
        /// pictures a second of 1080 lines for whoever picks them, and 30 for
        /// whoever leaves that open.</summary>
        [Theory]
        [InlineData(0, 30)]
        [InlineData(24, 24)]
        [InlineData(144, 60)]
        public void APictureMadeByHandOnTheProcessor_HasItsLimits(int frames, int given)
        {
            using var rig = new Rig();
            var maker = new Maker { Refuses = processor => processor ? null : new NotSupportedException("none") };
            var viewer = rig.Watch(maker);
            viewer.Wish = StreamWish.Of(new RemotePlayView { Custom = true, Frames = frames }, new LinkStreamWish(0, 1920, 1080, 240), true);
            rig.Until(() => maker.Shows is { OnProcessor: true });
            Assert.Equal(given, maker.Shows.Plan.Fps);
        }

        /// <summary>A viewer can say how many pictures and how many bits a second
        /// its decoder keeps up with, where that is less than its screen
        /// shows.</summary>
        [Theory]
        [InlineData(0, 0, 240, 22_118_400)]
        [InlineData(72, 0, 72, 6_635_520)]
        [InlineData(0, 5_000_000, 240, 5_000_000)]
        [InlineData(300, 80_000_000, 240, 22_118_400)]
        [InlineData(1, 1, 30, 1_000_000)]
        public void ADecodersLimits_AreKept(int rate, int bits, int fps, int most)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            viewer.Wish = viewer.Wish with { Quality = RemotePlayQuality.Best, Fps = 240, H264 = viewer.Wish.H264.Value with { Rate = rate, Bits = bits } };
            rig.Until(() => maker.Shows != null);
            Assert.Equal((fps, most), (maker.Shows.Plan.Fps, maker.Shows.Plan.MostRate));
        }

        /// <summary>A browser puts no picture together that has more than 2,048
        /// packets. So its encoder has no room for a larger one and is asked for
        /// none, which at 24 pictures a second leaves less than half of the 800
        /// Mbit/s that were picked. A linked PC gets all of them.</summary>
        /// <param name="most">Bits a second that the encoder is asked for at the
        /// most.</param>
        [Theory]
        [InlineData(2048, 24, 1_843_200, 353_894_400)]
        [InlineData(2048, 60, 1_843_200, 884_736_000)]
        [InlineData(0, 24, 8_333_333, int.MaxValue)]
        public void APictureForABrowser_FitsIntoItsPlaces(int places, int frames, int room, int most)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, path: new Packets { Keeps = places });
            viewer.Wish = StreamWish.Of(new RemotePlayView { Custom = true, Frames = frames, Kbit = 800_000 }, new LinkStreamWish(0, 1920, 1080, 240), true);
            rig.Until(() => maker.Shows?.Plan.MostRate == 800_000_000);
            var encoder = maker.Shows;
            Assert.Equal((frames, room), (encoder.Plan.Fps, (int)HardwareEncoder.Buffer(encoder.Plan)));

            Set(((MediaSender)Get(viewer, "_sender")).Rate, "_rate", 1e9);
            int took = encoder.Took;
            viewer.WantWhole();
            rig.Until(() => encoder.Took > took);
            Assert.InRange(encoder.Rate, Math.Min(0.99 * most, 900e6), most);
        }

        /// <summary>Each codec has its own limits.</summary>
        [Fact]
        public void TheLimitsOfOneCodec_SayNothingOfTheOther()
        {
            using var rig = new Rig();
            var maker = new Maker { NoHevc = _ => new NotSupportedException("none") };
            var viewer = rig.Watch(maker, hevc: true);
            viewer.Wish = viewer.Wish with
            {
                Quality = RemotePlayQuality.Best, Fps = 240,
                Hevc = viewer.Wish.Hevc.Value with { Rate = 144, Bits = 5_000_000 }, H264 = viewer.Wish.H264.Value with { Rate = 72, Bits = 2_000_000 },
            };
            rig.Until(() => maker.Shows != null);
            Assert.Equal(new[] { (PictureCodec.Hevc, 144, 5_000_000), (PictureCodec.H264, 72, 2_000_000) }, maker.Plans.Select(plan => (plan.Codec, plan.Fps, plan.MostRate)));
        }

        /// <summary>The display is read as often as the quickest of its viewers
        /// needs.</summary>
        [Fact]
        public void TheQuickestViewer_SetsTheCapturesPace()
        {
            using var rig = new Rig();
            Maker slow = new(), quick = new();
            rig.Watch(slow);
            rig.Until(() => slow.Shows != null);
            rig.Turn();
            Assert.Equal(60, rig.Pictures.Fps);
            var viewer = rig.Watch(quick);
            viewer.Wish = viewer.Wish with { Quality = RemotePlayQuality.Best, Fps = 240 };
            rig.Until(() => quick.Shows != null);
            rig.Turn();
            Assert.Equal(240, rig.Pictures.Fps);
            viewer.End();
            rig.Turn();
            Assert.Equal(60, rig.Pictures.Fps);
        }

        /// <summary>Intel's encoder for H.264 refuses more than 172 pictures a
        /// second, and AMD names 120 as the most for its own. So a card that refuses
        /// a quicker plan is asked for 120 at once, in the same codec. When it
        /// refuses that as well, it was only full. It gets a moment, and is asked
        /// for the whole rate again.</summary>
        [Theory]
        [InlineData(false, true, new[] { 240, 120 })]
        [InlineData(true, true, new[] { 240, 120 })]
        [InlineData(false, false, new[] { 240, 120, 240 })]
        [InlineData(true, false, new[] { 240, 120, 240 })]
        public void ARateTheCardRefuses_IsTriedAt120(bool hevc, bool ends, int[] rates)
        {
            using var rig = new Rig();
            int refusals = 2;
            var maker = new Maker { Minds = plan => (ends ? plan.Fps > 172 : refusals-- > 0) ? new InvalidOperationException("SetOutputType 0xC00D36B4") : null };
            var viewer = rig.Watch(maker, hevc);
            viewer.Wish = viewer.Wish with { Quality = RemotePlayQuality.Best, Fps = 240 };
            rig.Until(() => maker.Shows != null);
            Assert.Equal(rates, maker.Rates);
            Assert.All(maker.Codecs, codec => Assert.Equal(hevc ? PictureCodec.Hevc : PictureCodec.H264, codec));
            Assert.DoesNotContain(true, maker.Tries);
            Assert.Equal(ends ? 0 : 1, ((Queue<long>)Get(viewer, "_troubles")).Count);
        }

        /// <summary>A card that took 120 in place of 240 is asked for 240 again
        /// after a minute, and the viewer keeps its pictures meanwhile.</summary>
        [Fact]
        public void ARateThatWasRefused_IsAskedForAgain()
        {
            using var rig = new Rig();
            var maker = new Maker { Minds = plan => plan.Fps > 172 ? new InvalidOperationException("SetOutputType 0xC00D36B4") : null };
            var viewer = rig.Watch(maker);
            viewer.Wish = viewer.Wish with { Quality = RemotePlayQuality.Best, Fps = 240 };
            rig.Until(() => maker.Shows != null);
            var slower = maker.Shows;
            object left = Get(viewer, "_quickLeft");
            long Away() => (long)Get(left, "Until") - MediaClock.Now;
            Assert.InRange(Away(), StreamViewer.FirstAway - 20 * Second, StreamViewer.FirstAway);
            Set(left, "Until", 0L);
            rig.Until(() => Away() > 0);
            Assert.InRange(Away(), 2 * StreamViewer.FirstAway - 20 * Second, 2 * StreamViewer.FirstAway);
            rig.Turn();
            Assert.Equal((0, 3), (slower.Closed, maker.Tries.Count));
            maker.Minds = _ => null;
            Set(left, "Until", 0L);
            rig.Until(() => maker.Shows is { Plan.Fps: 240 });
            Assert.Equal(new[] { 240, 120, 240, 240 }, maker.Rates);
            Assert.Equal(1, slower.Closed);
        }

        /// <summary>An encoder takes the plan for 240 pictures a second and fails at
        /// its work. What was new about it is the rate, so the same codec goes on at
        /// 120. When that fails as well, the viewer does without HEVC, as after every
        /// fault of HEVC's.</summary>
        [Fact]
        public void AnEncoderThatFailsAtAQuickRate_GoesOnAt120()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: true);
            viewer.Wish = viewer.Wish with { Quality = RemotePlayQuality.Best, Fps = 240 };
            for (int made = 1; made <= 3; made++)
            {
                rig.Until(() => maker.Made.Count == made && maker.Shows != null);
                if (made < 3) maker.Shows.Fault = "ProcessInput 0x80004005";
            }
            Assert.Equal(new[] { (PictureCodec.Hevc, 240), (PictureCodec.Hevc, 120), (PictureCodec.H264, 120) }, maker.Plans.Select(plan => (plan.Codec, plan.Fps)));
            Assert.Empty(maker.Told);
        }

        /// <summary>An encoder for 240 pictures a second hung the card. The viewer
        /// does without the rate and without HEVC from then on.</summary>
        [Fact]
        public void AHangAtAQuickRate_CostsTheRateAndHevc()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: true);
            viewer.Wish = viewer.Wish with { Quality = RemotePlayQuality.Best, Fps = 240 };
            rig.Until(() => maker.Shows != null);
            rig.Hang();
            rig.Until(() => maker.Made.Count == 2 && maker.Shows != null);
            Assert.Equal(new[] { (PictureCodec.Hevc, 240), (PictureCodec.H264, 120) }, maker.Plans.Select(plan => (plan.Codec, plan.Fps)));
            Assert.DoesNotContain(true, maker.Tries);
        }

        /// <summary>An older card refuses a large picture in HEVC, and a quick rate
        /// too. It is asked for less of each until it takes one.</summary>
        [Fact]
        public void ASizeAndARateTheCardRefuses_AreBothLess()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: true);
            rig.Until(() => maker.Shows != null);
            maker.Minds = plan => plan.Width > 4096 || plan.Fps > 172 ? new InvalidOperationException("SetOutputType 0xC00D36B4") : null;
            rig.Widen(viewer);
            viewer.Wish = viewer.Wish with { Fps = 240 };
            rig.Until(() => maker.Made.Count == 2 && maker.Shows != null);
            Assert.Equal(new[] { (640, 60), (5120, 240), (5120, 120), (4096, 240), (4096, 120) }, maker.Plans.Select(plan => (plan.Width, plan.Fps)));
            Assert.All(maker.Codecs, codec => Assert.Equal(PictureCodec.Hevc, codec));
            Assert.Empty((Queue<long>)Get(viewer, "_troubles"));
        }

        /// <summary>The viewer's decoder has failed, so it takes H.264 alone. Later
        /// it takes HEVC again.</summary>
        [Fact]
        public void AViewerThatGivesUpHevc_GetsH264()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: true);
            var both = viewer.Wish;
            foreach (var (wish, codec) in new[] { (both, PictureCodec.Hevc), (both with { Hevc = null }, PictureCodec.H264), (both, PictureCodec.Hevc) })
            {
                viewer.Wish = wish;
                rig.Until(() => maker.Shows?.Plan.Codec == codec);
            }
            Assert.Equal(new[] { 1, 1, 0 }, maker.Made.Select(coder => coder.Closed));
        }

        /// <summary>A card without any encoder. The processor's makes H.264, and
        /// it is not asked for HEVC, which would cost it several times as
        /// much.</summary>
        [Fact]
        public void WhereTheProcessorEncodes_ItIsH264()
        {
            using var rig = new Rig();
            var maker = new Maker { NoHevc = _ => new NotSupportedException("none"), Refuses = processor => processor ? null : new NotSupportedException("none") };
            rig.Watch(maker, hevc: true);
            rig.Until(() => maker.Shows is { OnProcessor: true });
            Assert.Equal(new[] { PictureCodec.Hevc, PictureCodec.H264, PictureCodec.H264 }, maker.Codecs);
            Assert.Equal(new[] { false, false, true }, maker.Tries);
        }

        /// <summary>A viewer that decodes HEVC alone never gets H.264. A card
        /// that has no encoder for HEVC is asked once. One that is full, or whose
        /// encoder fails, gets three tries. Then the viewer is told that there is
        /// no picture.</summary>
        [Theory]
        [InlineData("none", 1)]
        [InlineData("full", 3)]
        [InlineData("fails", 3)]
        public void AViewerOfHevcAlone_GetsThatOrNothing(string card, int tries)
        {
            using var rig = new Rig();
            var maker = new Maker
            {
                NoHevc = _ => card == "none" ? new NotSupportedException(card) : card == "full" ? new InvalidOperationException("SetOutputType 0xC00D6D76") : null,
                Breaks = _ => card == "fails",
            };
            var packets = new Packets();
            var viewer = rig.Watch(maker, hevc: true, packets);
            viewer.Wish = viewer.Wish with { H264 = null };
            rig.Until(() => viewer.Ended);
            Assert.Equal(Enumerable.Repeat(PictureCodec.Hevc, tries), maker.Codecs);
            Assert.All(maker.Tries, processor => Assert.False(processor));
            Assert.All(maker.Made, coder => Assert.Equal(1, coder.Closed));
            Assert.Equal(RemotePlayEnd.Failed, Assert.Single(maker.Told));
            ((MediaSender)Get(viewer, "_sender")).Pump(MediaClock.Now);
            Assert.Empty(packets.Rtp);
        }

        /// <summary>The viewer gives up H.264 and keeps HEVC. It gets HEVC from the
        /// card, also when the processor made its H.264, and also when its own
        /// encoder for H.264 was the last one the card had room for. A card without
        /// an encoder for HEVC ends the watch.</summary>
        [Theory]
        [InlineData("has")]
        [InlineData("full")]
        [InlineData("none")]
        public void AViewerThatGivesUpH264_GetsHevcOrNothing(string card)
        {
            using var rig = new Rig();
            bool has = card != "none", full = card == "full";
            var maker = new Maker { NoHevc = _ => has ? null : new NotSupportedException("none"), Refuses = processor => processor || full ? null : new NotSupportedException("none") };
            if (full) maker.HasRoomFor(1);
            var viewer = rig.Watch(maker, hevc: true);
            var hevc = viewer.Wish.Hevc;
            viewer.Wish = viewer.Wish with { Hevc = null };
            rig.Until(() => maker.Shows != null);
            Assert.Equal(!full, maker.Shows.OnProcessor);
            viewer.Wish = viewer.Wish with { Hevc = hevc, H264 = null };
            rig.Until(() => viewer.Ended || maker.Shows is { Plan.Codec: PictureCodec.Hevc });
            Assert.Equal(!has, viewer.Ended);
            Assert.Equal(new[] { false, !full, false }, maker.Tries);
            if (has) Assert.Equal(new[] { 1, 0 }, maker.Made.Select(coder => coder.Closed));
            else Assert.Equal(RemotePlayEnd.Failed, Assert.Single(maker.Told));
        }

        /// <summary>An encoder may hand over its last picture while another one
        /// takes its place, or another viewer on the same connection. That picture
        /// is with the sender as a whole first, so its packets never stand among
        /// those of the next one. What comes later is dropped.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheLastPicture_IsWholeBeforeTheNext(bool ends)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var packets = new Packets();
            var viewer = rig.Watch(maker, path: packets);
            rig.Until(() => maker.Shows != null);
            var sender = (MediaSender)Get(viewer, "_sender");
            void Send() => Assert.True(SpinWait.SpinUntil(() => { sender.Pump(MediaClock.Now); return sender.Waiting == 0; }, Long));
            Send();
            packets.Rtp.Clear();
            var coder = maker.Shows;
            ThreadStart passes = ends ? new ThreadStart(viewer.End) : () => viewer.Let(rig.Pictures);
            Thread late = new(coder.Again), next = new(passes);
            lock (Get(sender, "_gate"))
            {
                late.Start();
                Assert.True(SpinWait.SpinUntil(() => late.ThreadState == ThreadState.WaitSleepJoin, Long));
                next.Start();
                Assert.False(next.Join(100));
            }
            Assert.True(late.Join(Long) && next.Join(Long));
            coder.Again();
            Send();
            Assert.Single(packets.Rtp);
        }

        // ─────────────────────────────────────────────
        //  An encoder in trouble
        // ─────────────────────────────────────────────

        /// <summary>A driver may not know the name of a constrained profile. It
        /// is asked for the plain one then. The first type it takes is the last one
        /// it is asked for. The type of what comes out names the codec. Neither that
        /// one nor the type of what goes in names the colors, at which some encoders
        /// break.</summary>
        [Theory]
        [InlineData(PictureCodec.H264, "640c", 257, "257")]
        [InlineData(PictureCodec.H264, "640c", 100, "257, 100")]
        [InlineData(PictureCodec.H264, "42e0", 256, "256")]
        [InlineData(PictureCodec.H264, "42e0", 66, "256, 66")]
        [InlineData(PictureCodec.H264, "6400", 100, "100")]
        [InlineData(PictureCodec.H264, "4d00", 77, "77")]
        [InlineData(PictureCodec.Hevc, "640c", 1, "1")]
        public void AnEncoderThatRefusesAProfile_IsAskedForThePlainOne(PictureCodec codec, string viewers, int takes, string asked)
        {
            Guid[] colors = [new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"), new("5fb0fce9-be5c-4935-a811-ec838f8eed93"), // MF_MT_VIDEO_PRIMARIES, MF_MT_TRANSFER_FUNCTION
                MediaFoundation.YuvMatrix, MediaFoundation.NominalRange];
            Assert.True(MediaFoundation.IsHere);
            using var encoder = new MadeUpCom();
            var tries = new List<uint>();
            var formats = new List<Guid>();
            int named = 0;
            uint Look(nint type)
            {
                formats.Add(MediaFoundation.Id(type, MediaFoundation.SubType));
                named += colors.Count(color => MediaFoundation.Number(type, color) != 0);
                return MediaFoundation.Number(type, MediaFoundation.Profile);
            }
            encoder.Has(16, (MadeUpCom.SetType)((_, _, type, _) =>
            {
                tries.Add(Look(type));
                return tries[^1] == takes ? 0 : unchecked((int)0xC00D36B4);
            }));
            encoder.Has(15, (MadeUpCom.SetType)((_, _, type, _) =>
            {
                Look(type);
                return 0;
            }));
            HardwareEncoder.TakeTypes(encoder.At, 0, 0, new EncoderPlan(640, 360, 60, 2_000_000, viewers, codec), 2_000_000);
            Assert.Equal(asked, string.Join(", ", tries));
            Assert.Equal(0, named);
            Assert.Equal(Enumerable.Repeat(codec == PictureCodec.Hevc ? MediaFoundation.Hevc : MediaFoundation.H264, tries.Count).Append(MediaFoundation.Nv12), formats);
        }

        /// <summary>An encoder that takes no type at all does not open, and the
        /// reason is its last answer.</summary>
        [Fact]
        public void AnEncoderThatRefusesEveryType_DoesNotOpen()
        {
            Assert.True(MediaFoundation.IsHere);
            using var encoder = new MadeUpCom();
            encoder.Has(16, (MadeUpCom.SetType)((_, _, _, _) => unchecked((int)0xC00D6D76)));
            var why = Assert.Throws<InvalidOperationException>(() => HardwareEncoder.TakeTypes(encoder.At, 0, 0, new EncoderPlan(640, 360, 60, 2_000_000, "640c"), 2_000_000));
            Assert.Contains("0xC00D6D76", why.Message);
        }

        /// <summary>An encoder may hand over events beside its answer. They go
        /// back to it, whatever the answer is: another type that it takes, one
        /// that it does not name or refuses, or an error.</summary>
        [Theory]
        [InlineData(0xC00D6D61, 0u, 0u, true)]
        [InlineData(0xC00D6D61, 0xC00D36B4, 0u, false)]
        [InlineData(0xC00D6D61, 0u, 0xC00D36B4, false)]
        [InlineData(0x80004005, 0u, 0u, false)]
        public void TheEventsOfAnAnswer_GoBack(uint answer, uint names, uint takes, bool goesOn)
        {
            using MadeUpCom encoder = new(), events = new(), another = new();
            encoder.Has(25, (MadeUpCom.Output)((nint _, uint _, uint _, ref MftOutput output, out uint status) =>
            {
                (output.Events, status) = (events.At, 0);
                return (int)answer;
            }));
            encoder.Has(14, (MadeUpCom.AvailableType)((nint _, uint _, uint _, out nint type) =>
            {
                type = names == 0 ? another.At : 0;
                return (int)names;
            }));
            encoder.Has(16, (MadeUpCom.SetType)((_, _, _, _) => (int)takes));
            var coder = RuntimeHelpers.GetUninitializedObject(typeof(HardwareEncoder));
            Set(coder, "_gate", new object());
            Set(coder, "_transform", encoder.At);
            var fault = Record.Exception(() => typeof(HardwareEncoder).GetMethod("TakeOutput", All).Invoke(coder, null));
            Assert.Equal(goesOn, fault == null);
            if (!goesOn) Assert.IsType<InvalidOperationException>(fault.InnerException);
            Assert.Equal(0, events.Held);
            Assert.Equal(answer == 0xC00D6D61 && names == 0 ? 0 : 1, another.Held);
        }

        /// <summary>The card's encoder closes on a thread of its own, which can take
        /// seconds. The card counts it until then, and so it says when that is
        /// over.</summary>
        [Fact]
        public void AnEncoderThatCloses_SaysWhenItIsGone()
        {
            using var transform = new MadeUpCom();
            using ManualResetEventSlim closes = new(), goesOn = new();
            transform.Has(23, (MadeUpCom.Message)((_, _, _) =>
            {
                closes.Set();
                goesOn.Wait();
                return 0;
            }));
            var coder = (HardwareEncoder)RuntimeHelpers.GetUninitializedObject(typeof(HardwareEncoder));
            Set(coder, "_textures", new nint[PictureFeed.Places]);
            Set(coder, "_gpu", RemotePlayPictureTests.Card.Renderer());
            Set(coder, "_transform", transform.At);
            coder.Dispose();
            bool began = closes.Wait(Long), early = ((IPictureEncoder)coder).Gone;
            goesOn.Set();
            Assert.True(SpinWait.SpinUntil(() => transform.Held == 0 && ((IPictureEncoder)coder).Gone, Long));
            Assert.Equal((true, false), (began, early));
        }

        /// <summary>An encoder that refuses a rate is asked for a tenth less with
        /// each picture, and then for more again. So it stays close to the most it
        /// takes, and has every lower rate at once. The log hears of it
        /// once.</summary>
        [Fact]
        public void ARefusedRate_EndsCloseToTheMostItTakes()
        {
            using var encoder = new MadeUpCom();
            var asked = new List<(Guid, int, long)>();
            long takes = 800_000_000;
            encoder.Has(9, (MadeUpCom.SetValue)((nint _, in Guid property, nint value) =>
            {
                asked.Add((property, Marshal.ReadInt16(value), Marshal.ReadInt64(value + 8)));
                return asked[^1].Item3 <= takes ? 0 : unchecked((int)0xC00D6D76);
            }));
            var coder = RuntimeHelpers.GetUninitializedObject(typeof(HardwareEncoder));
            Set(coder, "_codec", encoder.At);
            Set(coder, "_told", 50_000_000);
            Set(coder, "_most", (double)int.MaxValue);
            Set(coder, "<Plan>k__BackingField", new EncoderPlan(3840, 2160, 60, 1_000_000_000, "6400"));
            int Tell(int rate)
            {
                typeof(HardwareEncoder).GetMethod("TellRate", All).Invoke(coder, new object[] { rate });
                return (int)Get(coder, "_told");
            }
            int Lines() => PadForge.Engine.SdlDiagLog.Snapshot().Split('\n').Count(line => line.Contains("REMOTE PLAY encoder: stays at"));
            int before = Lines();
            Assert.Equal(50_000_000, Tell(1_000_000_000));
            Assert.Equal((MediaFoundation.MeanBitRate, 19, 1_000_000_000L), Assert.Single(asked));
            for (int i = 0; i < 4; i++) Tell(1_000_000_000);
            Assert.InRange(Tell(1_000_000_000), 700_000_000, 800_000_000);
            for (int i = 0; i < 40; i++) Tell(1_000_000_000);
            for (int i = 0; i < 100; i++) Assert.InRange(Tell(1_000_000_000), 770_000_000, 800_000_000);
            Assert.Equal(20_000_000, Tell(20_000_000));
            Tell(1_000_000_000);
            Assert.InRange(Tell(1_000_000_000), 700_000_000, 800_000_000);
            Assert.Equal(before + 1, Lines());

            // One that refuses for a moment has the whole rate soon after, and a lower one that was refused holds none up.
            takes = 30_000_000;
            Assert.Equal(20_000_000, Tell(20_000_000));
            for (int i = 0; i < 20; i++) Tell(60_000_000);
            takes = int.MaxValue;
            for (int i = 0; i < 200; i++) Tell(60_000_000);
            int now = Tell(60_000_000);
            Assert.InRange(now, 58_000_000, 60_000_000);
            takes = 0;
            Assert.Equal(now, Tell(1_000_000));
            takes = int.MaxValue;
            Assert.Equal(300_000_000, Tell(300_000_000));
        }

        /// <summary>No encoder is asked for more than its codec's highest level
        /// has. NVIDIA's for HEVC says yes to 801 Mbit/s and stays at the rate it
        /// had, for example when a game at 60 pictures a second has a plan of 240 in
        /// 4K and each of its pictures gets four shares.</summary>
        [Theory]
        [InlineData(PictureCodec.Hevc, 800_000_000L)]
        [InlineData(PictureCodec.H264, 1_000_000_000L)]
        public void NoEncoderIsAskedForMoreThanItsCodecHas(PictureCodec codec, long most)
        {
            using var encoder = new MadeUpCom();
            var asked = new List<long>();
            encoder.Has(9, (MadeUpCom.SetValue)((nint _, in Guid property, nint value) =>
            {
                asked.Add(Marshal.ReadInt64(value + 8));
                return 0;
            }));
            var coder = RuntimeHelpers.GetUninitializedObject(typeof(HardwareEncoder));
            Set(coder, "_codec", encoder.At);
            Set(coder, "_told", 50_000_000);
            Set(coder, "_most", (double)int.MaxValue);
            Set(coder, "<Plan>k__BackingField", new EncoderPlan(3840, 2160, 240, 201_600_000, "6400", codec));
            foreach (int rate in new[] { 1_612_800_000, int.MaxValue, 700_000_000 })
                typeof(HardwareEncoder).GetMethod("TellRate", All).Invoke(coder, new object[] { rate });
            Assert.Equal(new[] { most, 700_000_000 }, asked);
        }

        /// <summary>An encoder that is told each picture's coarseness hears the
        /// layer and the number, and the picture has the number on it. The first
        /// picture counts as a key frame, which nobody asks for.</summary>
        [Fact]
        public void EachPicturesCoarseness_GoesInWithIt()
        {
            const double Share = 8e6 / 8 / 60;
            Assert.True(MediaFoundation.IsHere);
            using var encoder = new MadeUpCom();
            var told = new List<(Guid, int, long)>();
            encoder.Has(9, (MadeUpCom.SetValue)((nint _, in Guid property, nint value) =>
            {
                told.Add((property, Marshal.ReadInt16(value), Marshal.ReadInt64(value + 8)));
                return 0;
            }));
            var coder = RuntimeHelpers.GetUninitializedObject(typeof(HardwareEncoder));
            PictureQp rule = new(1280 * 720, PictureQp.CoarsestHevc), same = new(1280 * 720, PictureQp.CoarsestHevc);
            Set(coder, "_codec", encoder.At);
            Set(coder, "_qp", rule);
            Set(coder, "_given", new (int, double, bool)[PictureFeed.Places]);
            Set(coder, "<Plan>k__BackingField", new EncoderPlan(1280, 720, 60, 20_000_000, "640c", PictureCodec.Hevc));
            Assert.Equal(0, MediaFoundation.MFCreateMemoryBuffer(16, out nint buffer));
            nint sample = MediaFoundation.Sample(buffer, 1, 60);
            try
            {
                int Goes(FedPicture picture)
                {
                    told.Clear();
                    typeof(HardwareEncoder).GetMethod("TellCoarseness", All).Invoke(coder, new object[] { picture, sample });
                    var (none, qp) = MediaFoundation.Pair(sample, MediaFoundation.PictureQpHere);
                    Assert.Equal(new[] { (MediaFoundation.SelectLayer, 19, 0L), (MediaFoundation.PictureQpNow, 21, qp) }, told);
                    Assert.Equal((0, (qp, Share, picture.Fresh)), (none, (((int, double, bool)[])Get(coder, "_given"))[picture.Number % PictureFeed.Places]));
                    return qp;
                }
                int first = Goes(new FedPicture(1, false, true, 8_000_000, 0));
                Assert.Equal(same.Next(Share, key: true, fresh: true), first);
                foreach (var each in new[] { rule, same }) each.Took(60_000, first, Share, key: true, fresh: true);
                Assert.Equal(same.Next(Share, key: false, fresh: true), Goes(new FedPicture(2, false, true, 8_000_000, 0)));
                Assert.Equal(same.Next(Share, key: false, fresh: false), Goes(new FedPicture(3, false, false, 8_000_000, 0)));
                Assert.Equal(same.Next(Share, key: true, fresh: false), Goes(new FedPicture(4, true, false, 8_000_000, 0)));
            }
            finally
            {
                ScreenDxgi.Release(ref sample);
                ScreenDxgi.Release(ref buffer);
            }
        }

        /// <summary>An encoder that stops at another rate is opened for coarseness and
        /// hears of no rate at all, neither by a property nor in its type, which some
        /// encoders refuse with a rate of 0. Each picture brings its own number. Every
        /// other encoder has the rate, the buffer and the finest number, and hears of
        /// another rate once. Only for HEVC it is told that a picture builds on one
        /// other.</summary>
        [Theory]
        [InlineData(PictureCodec.Hevc, "31.0.101.2146", true)]
        [InlineData(PictureCodec.Hevc, "32.0.101.5762", false)]
        [InlineData(PictureCodec.H264, "31.0.101.2146", false)]
        public void TheEncodersMode_DecidesWhatItIsTold(PictureCodec codec, string driver, bool coarse)
        {
            const int First = 8_000_000, Then = 12_000_000;
            Assert.True(MediaFoundation.IsHere);
            using var card = new RemotePlayPictureTests.Card();
            using MadeUpCom activate = new(), settings = new(), transform = new();
            var told = new List<(Guid Property, long Value)>();
            var rates = new List<uint?>(); // null where the type names none
            activate.Has(13, (MadeUpCom.GetText)((nint _, in Guid _, out nint text, out uint length) =>
            {
                (text, length) = (0, 0);
                return unchecked((int)0xC00D36E6);
            }));
            settings.Has(9, (MadeUpCom.SetValue)((nint _, in Guid property, nint value) =>
            {
                told.Add((property, Marshal.ReadInt64(value + 8)));
                return 0;
            }));
            transform.Has(16, (MadeUpCom.SetType)((_, _, type, _) =>
            {
                rates.Add(Marshal.GetDelegateForFunctionPointer<MadeUpCom.GetNumber>(ScreenDxgi.Slot(type, 7))(type, MediaFoundation.AverageBitrate, out uint rate) < 0 ? null : rate);
                return 0;
            }));
            foreach (int slot in new[] { 15, 24 }) transform.Has(slot, (MadeUpCom.SetType)((_, _, _, _) => 0)); // SetInputType, and ProcessInput with the same kinds of numbers

            var gpu = (StreamGpu)RuntimeHelpers.GetUninitializedObject(typeof(StreamGpu));
            RemotePlayPictureTests.Make(gpu, (StreamGpu.Intel, 0x9A49, Version.Parse(driver)));
            var coder = RuntimeHelpers.GetUninitializedObject(typeof(HardwareEncoder));
            Set(coder, "_gpu", gpu);
            Set(coder, "_gate", new object());
            Set(coder, "_activate", activate.At);
            Set(coder, "_codec", settings.At);
            Set(coder, "_transform", transform.At);
            Set(coder, "_given", new (int, double, bool)[PictureFeed.Places]);
            Set(coder, "_textures", Enumerable.Repeat(card.Texture(640, 360, format: StreamGpu.FormatNv12), PictureFeed.Places).ToArray());
            Set(coder, "<Plan>k__BackingField", new EncoderPlan(640, 360, 60, 20_000_000, "640c", codec));
            Guid[] Told(string name, object with)
            {
                told.Clear();
                typeof(HardwareEncoder).GetMethod(name, All).Invoke(coder, new[] { with });
                return told.Select(t => t.Property).ToArray();
            }

            Guid[] ofTheRate = [MediaFoundation.MeanBitRate, MediaFoundation.BufferSize, MediaFoundation.MinQp];
            var opened = Told("SetUp", First);
            Assert.Contains((MediaFoundation.RateControlMode, (long)(coarse ? MediaFoundation.EachPictureItsOwn : MediaFoundation.ConstantRate)), told);
            Assert.Equal(coarse ? [] : ofTheRate, opened.Intersect(ofTheRate));
            Assert.Equal<uint?>(coarse ? null : First, Assert.Single(rates));
            Assert.Equal(codec == PictureCodec.Hevc, told.Contains((MediaFoundation.MostReferences, 1)));

            Guid[] eachPicture = coarse ? [MediaFoundation.SelectLayer, MediaFoundation.PictureQpNow] : [];
            Assert.Equal(eachPicture, Told("Take", new FedPicture(1, false, true, First, 0)));
            Assert.Equal(coarse ? eachPicture : [MediaFoundation.MeanBitRate], Told("Take", new FedPicture(2, false, true, Then, 0)));
            Assert.Equal(eachPicture.Append(MediaFoundation.ForceKeyFrame), Told("Take", new FedPicture(3, true, true, Then, 0)));
        }

        /// <summary>A key picture has its parameter sets in front, and has them once.
        /// Most encoders send them with it. One that does not has them in its
        /// output's type. An encoder that is told each picture's coarseness goes by
        /// what the picture cost.</summary>
        [Theory]
        [InlineData(PictureCodec.Hevc, true, true)]
        [InlineData(PictureCodec.Hevc, true, false)]
        [InlineData(PictureCodec.Hevc, false, false)]
        [InlineData(PictureCodec.H264, true, true)]
        [InlineData(PictureCodec.H264, true, false)]
        [InlineData(PictureCodec.H264, false, false)]
        public void AKeyPicture_HasItsSetsOnce(PictureCodec codec, bool key, bool brings)
        {
            const int Number = 7, Qp = 30;
            const double Share = 8e6 / 8 / 60;
            static byte[] Unit(int first, int length = 3) => [0, 0, 0, 1, (byte)first, .. Enumerable.Repeat((byte)0x55, length)];
            bool hevc = codec == PictureCodec.Hevc;
            byte[] sets = hevc ? [.. Unit(32 << 1), .. Unit(33 << 1), .. Unit(34 << 1)] : [.. Unit(0x67), .. Unit(0x68)];
            byte[] slice = Unit(hevc ? (key ? 19 : 1) << 1 : key ? 0x65 : 0x41, 30_000), sent = brings ? [.. sets, .. slice] : slice, expected = key ? [.. sets, .. slice] : slice;

            Assert.True(MediaFoundation.IsHere);
            Assert.Equal(0, MediaFoundation.MFCreateMemoryBuffer((uint)sent.Length, out nint buffer));
            sent.CopyTo(MediaFoundation.Lock(buffer, room: true));
            MediaFoundation.Unlock(buffer);
            MediaFoundation.SetLength(buffer, (uint)sent.Length);
            nint sample = MediaFoundation.Sample(buffer, Number, 60), type = MediaFoundation.TypeOf(hevc ? MediaFoundation.Hevc : MediaFoundation.H264);
            if (key) MediaFoundation.Set(sample, MediaFoundation.CleanPoint, 1u);
            Assert.Equal(0, Marshal.GetDelegateForFunctionPointer<MadeUpCom.SetBytes>(ScreenDxgi.Slot(type, 26))(type, MediaFoundation.SequenceHeader, sets, (uint)sets.Length));
            using var encoder = new MadeUpCom();
            encoder.Has(25, (MadeUpCom.Output)((nint _, uint _, uint _, ref MftOutput output, out uint status) =>
            {
                (output.Sample, status) = (sample, 0);
                return 0;
            }));
            encoder.Has(18, (MadeUpCom.CurrentType)((nint _, uint _, out nint current) =>
            {
                Marshal.AddRef(current = type);
                return 0;
            }));

            var came = new List<(byte[], long)>();
            var feed = new PictureFeed(_ => true);
            PictureQp rule = hevc ? new(1280 * 720, PictureQp.CoarsestHevc) : null, same = new(1280 * 720, PictureQp.CoarsestHevc);
            var given = new (int, double, bool)[PictureFeed.Places];
            given[Number % PictureFeed.Places] = (Qp, Share, true);
            var coder = RuntimeHelpers.GetUninitializedObject(typeof(HardwareEncoder));
            Set(coder, "_gate", new object());
            Set(coder, "_transform", encoder.At);
            Set(coder, "_feed", feed);
            Set(coder, "_qp", rule);
            Set(coder, "_given", given);
            Set(coder, "_out", (EncodedPicture)((bytes, number) => came.Add((bytes.ToArray(), number))));
            Set(coder, "<Plan>k__BackingField", new EncoderPlan(1280, 720, 60, 20_000_000, "640c", codec));
            try { typeof(HardwareEncoder).GetMethod("TakeOutput", All).Invoke(coder, null); }
            finally
            {
                Marshal.Release(type);
                Marshal.Release(buffer);
                Assert.True(feed.End(Long));
            }
            var (picture, which) = Assert.Single(came);
            Assert.Equal(Number, which);
            Assert.Equal(expected, picture);

            if (rule == null) return;
            int before = same.Next(Share, key, true);
            same.Took(sent.Length, Qp, Share, key, true);
            Assert.NotEqual(before, same.Next(Share, key, true));
            foreach (bool whole in new[] { true, false }) Assert.Equal(same.Next(Share, whole, true), rule.Next(Share, whole, true));
        }

        /// <summary>One viewer's encoder fails at every picture. It gets a new
        /// one twice and then the processor's, which shows the picture. When
        /// that one fails as often, the viewer is told that there is no picture.
        /// The other viewer of the same display keeps the encoder it
        /// had.</summary>
        [Fact]
        public void AnEncodersTrouble_IsItsViewersAlone()
        {
            using var rig = new Rig();
            Maker bad = new() { Breaks = coder => !coder.OnProcessor }, good = new();
            StreamViewer first = rig.Watch(bad), second = rig.Watch(good);
            rig.Until(() => bad.Shows is { OnProcessor: true });
            Assert.Equal(new[] { false, false, false, true }, bad.Tries);
            Assert.Equal(new[] { 1, 1, 1, 0 }, bad.Made.Select(coder => coder.Closed));
            Assert.Empty(bad.Told);

            bad.Breaks = _ => true;
            rig.Until(() =>
            {
                first.WantWhole();
                return first.Ended;
            });
            rig.Turn();
            Assert.Equal(RemotePlayEnd.Failed, Assert.Single(bad.Told));
            Assert.All(bad.Made, coder => Assert.Equal(1, coder.Closed));
            Assert.Same(second, Assert.Single(rig.Viewers));
            Assert.Equal(0, Assert.Single(good.Made).Closed);
            Assert.Empty(good.Told);
        }

        /// <summary>The card's encoder for H.264 hangs the card again and again. The
        /// third time within a minute it is left for the processor's, which stays
        /// when the card hangs once more.</summary>
        [Fact]
        public void AnEncoderThatHangsTheCard_IsLeftForTheProcessors()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            for (int time = 1; time <= 4; time++)
            {
                rig.Until(() => maker.Made.Count == time && maker.Shows != null);
                rig.Hang();
            }
            rig.Until(() => maker.Made.Count == 5 && maker.Shows != null);
            Assert.Equal(new[] { false, false, false, true, true }, maker.Tries);
            Assert.Empty((Queue<long>)Get(viewer, "_troubles"));
            Assert.Empty(maker.Told);
        }

        /// <summary>A card gives a program only so many encoders, and one that
        /// did not open may open a moment later. The viewer stays on the
        /// card.</summary>
        [Fact]
        public void AnEncoderThatDidNotOpen_IsTriedAgain()
        {
            using var rig = new Rig();
            var maker = new Maker();
            maker.Refuses = _ => maker.Tries.Count == 1 ? new InvalidOperationException("SetOutputType 0xC00D6D76") : null;
            rig.Watch(maker);
            rig.Until(() => maker.Shows != null);
            Assert.Equal(new[] { false, false }, maker.Tries);
        }

        /// <summary>A card that has no encoder is asked once.</summary>
        [Fact]
        public void ACardWithoutAnEncoder_IsAskedOnce()
        {
            using var rig = new Rig();
            var maker = new Maker { Refuses = processor => processor ? null : new NotSupportedException("no encoder on this graphics card") };
            var viewer = rig.Watch(maker);
            rig.Until(() => maker.Shows != null);
            Assert.Equal(new[] { false, true }, maker.Tries);
            Assert.Equal(long.MaxValue, Get(Get(viewer, "_cardLeft"), "Until"));
        }

        /// <summary>A card that had no room is asked again after a minute, and
        /// after two when it still has none. The viewer keeps its picture from
        /// the processor meanwhile.</summary>
        [Fact]
        public void AFullCard_IsAskedAgainLater()
        {
            using var rig = new Rig();
            bool full = true;
            var maker = new Maker { Refuses = processor => full && !processor ? new InvalidOperationException("SetOutputType 0xC00D6D76") : null };
            var viewer = rig.Watch(maker);
            object left = Get(viewer, "_cardLeft");
            long Away() => (long)Get(left, "Until") - MediaClock.Now;
            rig.Until(() => maker.Shows != null);
            Assert.Equal(new[] { false, false, false, true }, maker.Tries);
            Assert.InRange(Away(), StreamViewer.FirstAway - 20 * Second, StreamViewer.FirstAway);

            Set(left, "Until", 0L);
            rig.Until(() => Away() > 0);
            Assert.InRange(Away(), 2 * StreamViewer.FirstAway - 20 * Second, 2 * StreamViewer.FirstAway);
            Assert.Equal((5, 0), (maker.Tries.Count, Assert.Single(maker.Made).Closed));

            full = false;
            Set(left, "Until", 0L);
            rig.Until(() => maker.Shows is { OnProcessor: false });
            Assert.Equal(new[] { 1, 0 }, maker.Made.Select(coder => coder.Closed));
        }

        /// <summary>The display went to another graphics card while an encoder
        /// opened for the one before. What became of that encoder says nothing
        /// about the new card, also when it hung the former one, and one that did
        /// open is closed. So is one that was in use.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnEncoderOfTheFormerCard_CountsForNothing(bool opened)
        {
            using var rig = new Rig();
            var maker = new Maker();
            maker.Refuses = _ => maker.Tries.Count == 1 && !opened ? new InvalidOperationException("CreateTexture2D 0x887A0005") : null;
            maker.Go.Reset();
            var viewer = rig.Watch(maker);
            rig.Until(() => !maker.Tries.IsEmpty);
            rig.Hang(card: 1);
            maker.Go.Set();
            rig.Until(() => maker.Shows != null);
            if (opened) Assert.Equal((0, 1), (maker.Made.First().Took, maker.Made.First().Closed));

            var used = maker.Shows;
            rig.Hang(card: 2);
            rig.Until(() => maker.Shows is { } now && now != used);
            Assert.Equal(1, used.Closed);
            Assert.Equal(new[] { false, false, false }, maker.Tries);
            Assert.Empty((Queue<long>)Get(viewer, "_troubles"));
        }

        /// <summary>The encoder opened, and then the card has no room for the
        /// picture that belongs to it. The display's thread starts over, and the
        /// encoder is closed.</summary>
        [Fact]
        public void AnEncoderWithoutRoomForItsPicture_IsClosed()
        {
            using var rig = new Rig();
            var maker = new Maker { Size = (100_000, 100_000) };
            var viewer = rig.Watch(maker);
            Assert.Throws<InvalidOperationException>(() => rig.Until(() => false));
            viewer.Let(rig.Pictures);
            viewer.LetAll(rig.Pictures);
            Assert.Equal(1, Assert.Single(maker.Made).Closed);
        }

        /// <summary>A screen stands still, and every viewer has all of it. An
        /// encoder that takes another one's place then still shows it, though
        /// nothing on the screen changes.</summary>
        [Fact]
        public void AStillScreen_IsShownByANewEncoder()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            rig.Until(() => maker.Shows != null && rig.Rests(viewer));
            Assert.Equal(0, rig.Pictures.Unread);
            maker.Shows.Fault = "encoder event 1 0x887A0006";
            rig.Until(() => maker.Made.Count == 2 && maker.Shows != null && rig.Rests(viewer));
        }

        // ─────────────────────────────────────────────
        //  A viewer that goes
        // ─────────────────────────────────────────────

        /// <summary>One viewer ends while the display's thread sees another one
        /// off. Its encoder is closed as well.</summary>
        [Fact]
        public void AViewerThatEndsMeanwhile_ClosesItsEncoder()
        {
            using var rig = new Rig();
            Maker late = new(), first = new();
            StreamViewer second = rig.Watch(late), gone = rig.Watch(first);
            rig.Until(() => late.Shows != null && first.Shows != null);
            first.Closes = second.End;
            gone.End();
            Assert.True(rig.Turn());
            Assert.False(rig.Turn());
            Assert.Equal((1, 1), (Assert.Single(first.Made).Closed, Assert.Single(late.Made).Closed));
        }

        /// <summary>A phone that went dark has no encoder, not even one that was
        /// still being opened, because the card has only so many. It gets a new
        /// one when somebody looks at it again.</summary>
        [Fact]
        public void APhoneInTheDark_HasNoEncoder()
        {
            using var rig = new Rig();
            Maker awake = new(), dark = new();
            rig.Watch(awake);
            var phone = rig.Watch(dark);
            rig.Until(() => awake.Shows != null && dark.Shows != null);
            phone.Resting = true;
            rig.Turn();
            Assert.Equal((1, 0), (dark.Made.Single().Closed, awake.Made.Single().Closed));

            dark.Go.Reset();
            phone.Resting = false;
            rig.Until(() => dark.Tries.Count == 2);
            phone.Resting = true;
            rig.Turn();
            dark.Go.Set();
            Assert.True(SpinWait.SpinUntil(() => dark.Made.Count == 2 && dark.Made.Last().Closed == 1, Long));

            phone.Resting = false;
            rig.Until(() => dark.Made.Count == 3 && dark.Shows != null);
            Assert.Equal(new[] { 1, 1, 0 }, dark.Made.Select(coder => coder.Closed));
            Assert.Single(awake.Made);
        }

        /// <summary>Two windows show the main display, and one of them picked it by
        /// its name. The other one is minimized, and meanwhile another display becomes
        /// the main one. The display's thread goes on for the first one and tells nobody
        /// who rests. The other one goes to the new main display when it is back. It
        /// does not wake up before, so nothing more of the former one is sent, and the
        /// displays are told once it is there. It is the same while its connection is
        /// not up yet, and a window that has ended goes nowhere.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AWindowThatComesBack_GoesToTheDisplayThatIsTheMainOneNow(bool connected)
        {
            const string One = @"\\.\DISPLAY1", Two = @"\\.\DISPLAY2";
            using var rig = new Rig();
            var maker = new Maker();
            RemotePlayDisplay[] displays = [new(One, 2560, 1600, true), new(Two, 1920, 1080, false)];
            void MainIs(string id) => displays = displays.Select(d => d with { Main = d.Id == id }).ToArray();
            var shown = new List<(string Display, StreamViewer Viewer)>();
            var host = new RemotePlayHost(new RemotePlaySessions(new RemotePlayStore()), () => displays, (display, viewer) =>
            {
                shown.Add((display, viewer));
                Set(viewer, "_open", (EncoderMaker)maker.Open);
                if (display == One) rig.Viewers.Add(viewer);
            });
            RemotePlayStream Watch(string pick)
            {
                var plan = new MediaPlan { Video = 96, VideoExtensions = new RtpExtensions(1, 0, 0, null) };
                var stream = new RemotePlayStream(host, new RemotePlayPictureTests.NoPath(), () => { }, plan, "640c", new LinkStreamWish(0, 1920, 1080, 60));
                stream.See(new RemotePlayView { Display = pick });
                if (connected) stream.Start();
                return stream;
            }
            RemotePlayStream main = Watch(""), named = Watch(One);
            StreamViewer former = shown[0].Viewer, other = shown[1].Viewer;
            string told = null;
            main.DisplaysChanged = () => told = shown[^1].Display;
            main.Rest(true);
            main.Rest(false);
            Assert.Equal((2, false, false), (shown.Count, former.Ended, former.Resting));

            main.Rest(true);
            MainIs(Two);
            rig.Pictures.Opened = true;                               // Windows ended the capture for it, and the next one has begun
            rig.Turn();
            Assert.False(rig.Pictures.Opened);
            main.Rest(false);
            Assert.Equal((3, Two, Two), (shown.Count, shown[^1].Display, told));
            var now = shown[^1].Viewer;
            Assert.Equal((true, true, false), (former.Ended, former.Resting, other.Ended));
            Assert.Equal((false, false, !connected), (now.Ended, now.Resting, now.Starting));
            main.Start();
            Assert.False(now.Starting);

            main.Rest(true);
            main.End();
            MainIs(One);
            main.Rest(false);
            Assert.Equal((3, true), (shown.Count, now.Ended));
            named.End();
        }

        // ─────────────────────────────────────────────
        //  A display in trouble
        // ─────────────────────────────────────────────

        /// <summary>A display is there, and its capture does not open or gives
        /// nothing. After eight seconds the viewer is told that there is no
        /// picture. The time does not run while nobody looks.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ADisplayThatGivesNothing_IsToldToTheViewer(bool opens)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            rig.Pictures.Rest();
            if (opens) rig.Screen = new Still(null);
            rig.Turn();
            long since = rig.Pictures.Unread;
            Assert.InRange(since, 1, MediaClock.Now);
            rig.Turn();
            Assert.Equal((since, false), (rig.Pictures.Unread, viewer.Ended));

            Put(rig.Pictures, "Unread", since - DisplayStream.BareLife);
            rig.Turn();
            Assert.True(viewer.Ended);
            Assert.Equal(RemotePlayEnd.Failed, Assert.Single(maker.Told));
            rig.Pictures.Rest();
            Assert.Equal(0, rig.Pictures.Unread);
        }

        /// <summary>The PC had no display for a moment, and nobody looked from
        /// then on. When somebody looks again, a display that was switched off
        /// needs a moment to be there. The eight seconds begin with that
        /// look.</summary>
        [Fact]
        public void ARest_ForgetsThatThereWasNoDisplay()
        {
            using var rig = new Rig();
            Put(rig.Pictures, "Bare", MediaClock.Now - DisplayStream.BareLife);
            rig.Pictures.Rest();
            Assert.Equal(0, rig.Pictures.Bare);
        }

        /// <summary>Each time the display is opened its viewers hear, once, that
        /// the PC's displays may be others now. So they do when the thread had to
        /// make everything anew and the first open finds another display.</summary>
        [Fact]
        public void AnOpenAfterAFailure_IsToldToTheViewers()
        {
            using var rig = new Rig();
            var viewer = rig.Watch(new Maker());
            int told = 0;
            viewer.DisplaysChanged = () => told++;
            void Opens()
            {
                Put(rig.Pictures, "Opened", true);
                rig.Turn();
                rig.Turn();
            }
            rig.Turn();
            Assert.Equal(0, told);
            Opens();
            Assert.Equal(1, told);
            rig.StartOver();
            Opens();
            Assert.Equal(2, told);
        }

        /// <summary>A viewer that is owed a picture while there is none does not
        /// keep the thread busy.</summary>
        [Fact]
        public void WithoutAPicture_TheThreadWaits()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            rig.Until(() => maker.Shows != null);
            Do(rig.Pictures, "DropPicture");
            viewer.WantWhole();
            int turns = 0;
            for (long end = MediaClock.Now + Second / 5; MediaClock.Now < end; turns++) rig.Turn();
            Assert.InRange(turns, 1, 100);
        }

        /// <summary>When a display or its driver has gone, Windows' capture can
        /// fail at its own end. PadForge goes on.</summary>
        [Fact]
        public void ACaptureThatClosesBadly_LeavesNoError()
        {
            using var rig = new Rig();
            var screen = rig.Screen;
            (screen.AtClose, screen.Then) = (new COMException("The object invoked has disconnected from its clients.", unchecked((int)0x80010108)), ScreenGrabResult.Lost);
            Assert.True(rig.Pictures.Look(0));
            Assert.False(rig.Pictures.Look(0));
            Assert.Equal((1, null), (screen.Closed, rig.Screen));
            rig.Screen = new Still(null) { AtClose = screen.AtClose };
            rig.Pictures.Rest();
            Assert.Null(rig.Screen);
        }

        /// <summary>The driver ended the device that encodes, and the one that
        /// reads the display goes on. Its pictures would go nowhere, so the
        /// display is opened again, with two new devices.</summary>
        [Fact]
        public void WhenOneDeviceIsGone_TheDisplayIsOpenedAgain()
        {
            using var rig = new Rig();
            var (screen, works) = (rig.Screen, rig.Pictures.Gpu);
            Assert.True(rig.Pictures.Look(0));
            Assert.True(rig.Pictures.HasPicture);
            using var gone = new RemotePlayPictureTests.LostCard(works) { Lost = true };
            Put(rig.Pictures, "Gpu", gone.Gpu);
            bool still = rig.Pictures.HasPicture;
            rig.Pictures.Look(0);
            Put(rig.Pictures, "Gpu", works);
            Assert.Equal((false, 1, null), (still, screen.Closed, rig.Screen));
        }
    }
}
