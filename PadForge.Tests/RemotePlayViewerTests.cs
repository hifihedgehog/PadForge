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
    public class RemotePlayViewerTests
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
            private nint _texture = gpu.Texture(640, 360, StreamGpu.FormatNv12, StreamGpu.ShaderDraws);

            public int Took, Closed;
            private readonly bool _hevc = plan.Codec == PictureCodec.Hevc;
            public bool OnProcessor => processor;
            public EncoderPlan Plan { get; init; } = plan;
            public string Fault { get; set; }
            public nint Next(long now) => _texture;
            public void SetRate(int rate) { }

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
            public Func<Coder, bool> Breaks = _ => false;
            public Action Closes;
            public (int Width, int Height)? Size;

            /// <summary>The newest one that got a picture, or null.</summary>
            public Coder Shows => Made.LastOrDefault() is { Took: > 0 } last ? last : null;

            public IPictureEncoder Open(StreamGpu gpu, EncoderPlan plan, int rate, bool processor, EncodedPicture output)
            {
                Plans.Enqueue(plan);
                Tries.Enqueue(processor);
                Go.Wait();
                if ((plan.Codec == PictureCodec.Hevc ? NoHevc(plan) : Refuses(processor)) is { } why)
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
        private sealed class MadeUpCom : IDisposable
        {
            public delegate uint Counts(nint self);
            public delegate int SetType(nint self, uint stream, nint type, uint flags);
            public delegate int AvailableType(nint self, uint stream, uint index, out nint type);
            public delegate int Output(nint self, uint flags, uint count, ref MftOutput output, out uint status);
            /// <summary>The value is a VARIANT, with its type at 0 and its number
            /// at 8.</summary>
            public delegate int SetValue(nint self, in Guid property, nint value);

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

            /// <summary>Puts the display on another graphics card.</summary>
            public void Move()
            {
                Do(Pictures, "Drop");
                StreamGpu gpu = RemotePlayPictureTests.Card.Renderer(), reader = RemotePlayPictureTests.Card.Renderer();
                Put(Pictures, "Gpu", gpu);
                Put(Pictures, "Work", new PictureWork(gpu.Device, gpu.Context));
                Set(Pictures, "_reader", reader);
                Screen = new Still(reader);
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
        /// 720 there. One whose pictures come slower than 30 times counts as one
        /// at 60, since the network may be what holds them up.</summary>
        [Theory]
        [InlineData(30, 8_000_000, 1080)]
        [InlineData(24, 6_000_000, 1080)]
        [InlineData(60, 8_000_000, 1080)]
        [InlineData(120, 8_000_000, 720)]
        [InlineData(30, 5_000_000, 720)]
        public void TheLines_GoByThePicturesThatCome(int often, int line, int lines)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker);
            viewer.Wish = new StreamWish(RemotePlayQuality.Best, 1920, 1080, 120, 1);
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
                now = plan(rig.Pictures, viewer.Wish, false, time);
            }
            Assert.Equal((120, lines), (now.Fps, now.Height));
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
        /// time is the last on that card, and another card is tried.</summary>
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
            rig.Until(() => maker.Shows is { Plan.Codec: PictureCodec.Hevc });
        }

        /// <summary>The card has room for one encoder, and another size needs a
        /// new one. The viewer's own goes first then. The card counts it for a
        /// moment more, so the next tries wait 100 and 200 ms, and HEVC
        /// stays.</summary>
        [Fact]
        public void AnotherSizeOnAFullCard_StaysHevc()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var times = new List<long>();
            bool closing = true;
            maker.NoHevc = _ =>
            {
                times.Add(MediaClock.Now);
                bool open = maker.Made.Any(coder => coder.Closed == 0), counts = open || !maker.Made.IsEmpty && closing;
                if (!open && counts) closing = false; // by the next try it has closed
                return counts ? new InvalidOperationException("SetOutputType 0xC00D6D76") : null;
            };
            var viewer = rig.Watch(maker, hevc: true);
            rig.Until(() => maker.Shows != null);
            viewer.Wish = viewer.Wish with { Long = 600, Short = 300 };
            rig.Until(() => maker.Shows is { Plan.Height: 300 });
            Assert.Equal(Enumerable.Repeat(PictureCodec.Hevc, 4), maker.Codecs);
            Assert.Equal(new[] { 1, 0 }, maker.Made.Select(coder => coder.Closed));
            Assert.InRange(times[2] - times[1], 100 * Millisecond, Long * Millisecond);
            Assert.InRange(times[3] - times[2], 200 * Millisecond, Long * Millisecond);
        }

        /// <summary>A wide display in the best quality, and a card that refuses so
        /// large a picture in HEVC. An older card's encoder ends at 4096 by 2176, so
        /// that is tried at once, and the card is not asked for more later. When it
        /// refuses that as well, it was only full. It gets a moment, and is asked
        /// for the whole picture again.</summary>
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
            Set(rig.Pictures, "_width", 5120u);
            Set(rig.Pictures, "_height", 1440u);
            viewer.Wish = new StreamWish(RemotePlayQuality.Best, 7680, 4320, 60, 1) { Hevc = new LinkCodec(PictureCodec.Hevc, 8192, 4352) };
            rig.Until(() => maker.Made.Count == 2 && maker.Shows != null);
            Assert.Equal(widths[^1] * 1440 / 5120, maker.Shows.Plan.Height);
            viewer.Wish = viewer.Wish with { Fps = 50 };
            rig.Until(() => maker.Made.Count == 3 && maker.Shows != null);
            Assert.Equal(widths, maker.Plans.Select(plan => plan.Width));
            Assert.All(maker.Codecs, codec => Assert.Equal(PictureCodec.Hevc, codec));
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
        /// card, also when the processor made its H.264. A card without an encoder
        /// for it ends the watch.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AViewerThatGivesUpH264_GetsHevcOrNothing(bool has)
        {
            using var rig = new Rig();
            var maker = new Maker { NoHevc = _ => has ? null : new NotSupportedException("none"), Refuses = processor => processor ? null : new NotSupportedException("none") };
            var viewer = rig.Watch(maker, hevc: true);
            var hevc = viewer.Wish.Hevc;
            viewer.Wish = viewer.Wish with { Hevc = null };
            rig.Until(() => maker.Shows is { OnProcessor: true });
            viewer.Wish = viewer.Wish with { Hevc = hevc, H264 = null };
            rig.Until(() => viewer.Ended || maker.Shows is { Plan.Codec: PictureCodec.Hevc });
            Assert.Equal(!has, viewer.Ended);
            Assert.Equal(new[] { false, true, false }, maker.Tries);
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
        /// is asked for the plain one then. One that does not take the colors
        /// keeps its profile. The first type it takes is the last one it is
        /// asked for.</summary>
        [Theory]
        [InlineData("640c", 257, true, "257 colors")]
        [InlineData("640c", 257, false, "257 colors, 257")]
        [InlineData("640c", 100, true, "257 colors, 257, 100 colors")]
        [InlineData("640c", 100, false, "257 colors, 257, 100 colors, 100")]
        [InlineData("42e0", 256, true, "256 colors")]
        [InlineData("42e0", 66, true, "256 colors, 256, 66 colors")]
        [InlineData("6400", 100, true, "100 colors")]
        [InlineData("4d00", 77, false, "77 colors, 77")]
        public void AnEncoderThatRefusesAProfile_IsAskedForThePlainOne(string viewers, int takes, bool takesColors, string asked)
        {
            Assert.True(MediaFoundation.IsHere);
            using var encoder = new MadeUpCom();
            var tries = new List<string>();
            encoder.Has(16, (MadeUpCom.SetType)((_, _, type, _) =>
            {
                uint profile = MediaFoundation.Number(type, MediaFoundation.Profile);
                bool colors = MediaFoundation.Number(type, MediaFoundation.Primaries) != 0;
                tries.Add(profile + (colors ? " colors" : ""));
                return profile == takes && (takesColors || !colors) ? 0 : unchecked((int)0xC00D36B4);
            }));
            encoder.Has(15, (MadeUpCom.SetType)((_, _, _, _) => 0));
            HardwareEncoder.TakeTypes(encoder.At, 0, 0, new EncoderPlan(640, 360, 60, 2_000_000, viewers), 2_000_000);
            Assert.Equal(asked, string.Join(", ", tries));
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

        /// <summary>An encoder that refuses a rate keeps the one it has. It is
        /// asked again with every picture, and the log hears of it once.</summary>
        [Fact]
        public void ARefusedRate_IsAskedForAgain()
        {
            using var encoder = new MadeUpCom();
            var asked = new List<(Guid, int, long)>();
            int answer = unchecked((int)0x80070057);
            encoder.Has(9, (MadeUpCom.SetValue)((nint _, in Guid property, nint value) =>
            {
                asked.Add((property, Marshal.ReadInt16(value), Marshal.ReadInt64(value + 8)));
                return answer;
            }));
            var coder = RuntimeHelpers.GetUninitializedObject(typeof(HardwareEncoder));
            Set(coder, "_codec", encoder.At);
            Set(coder, "_told", 8_100_000);
            void Tell() => typeof(HardwareEncoder).GetMethod("TellRate", All).Invoke(coder, new object[] { 23_400_000 });
            int Lines() => PadForge.Engine.SdlDiagLog.Snapshot().Split('\n').Count(line => line.Contains("REMOTE PLAY encoder: stays at"));
            int before = Lines();
            Tell();
            Tell();
            Assert.Equal((8_100_000, before + 1), ((int)Get(coder, "_told"), Lines()));
            answer = 0;
            Tell();
            Assert.Equal(23_400_000, Get(coder, "_told"));
            Assert.Equal(Enumerable.Repeat((MediaFoundation.MeanBitRate, 19, 23_400_000L), 3), asked);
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
        /// about the new card, and one that did open is closed. So is one that
        /// was in use.</summary>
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
            rig.Move();
            maker.Go.Set();
            rig.Until(() => maker.Shows != null);
            if (opened) Assert.Equal((0, 1), (maker.Made.First().Took, maker.Made.First().Closed));

            var used = maker.Shows;
            rig.Move();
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
