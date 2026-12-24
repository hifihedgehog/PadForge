using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using PadForge.Common.Input.ScreenColor;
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

        private static FedPicture Picture(long number, long now) => new(number, number == 1, 8_000_000, now);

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
            public bool OnProcessor => processor;
            public EncoderPlan Plan { get; init; } = plan;
            public string Fault { get; set; }
            public nint Next(long now) => _texture;
            public void SetRate(int rate) { }

            public void Submit(long number, bool key, bool fresh, long now)
            {
                Took++;
                if (maker.Breaks(this)) Fault = "ProcessInput 0x80004005";
                else output(key || number == 1 ? s_whole : s_part, number);
            }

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
            public readonly ConcurrentQueue<Coder> Made = new();
            public readonly List<RemotePlayEnd> Told = new();
            /// <summary>Holds up whoever opens one.</summary>
            public readonly ManualResetEventSlim Go = new(true);
            /// <summary>Why one does not open, or null. True is the
            /// processor's.</summary>
            public Func<bool, Exception> Refuses = _ => null;
            public Func<Coder, bool> Breaks = _ => false;
            public Action Closes;
            public (int Width, int Height)? Size;

            /// <summary>The newest one that got a picture, or null.</summary>
            public Coder Shows => Made.LastOrDefault() is { Took: > 0 } last ? last : null;

            public IPictureEncoder Open(StreamGpu gpu, EncoderPlan plan, int rate, bool processor, EncodedPicture output)
            {
                Tries.Enqueue(processor);
                Go.Wait();
                if (Refuses(processor) is { } why)
                {
                    gpu.Dispose();
                    throw why;
                }
                var made = new Coder(this, gpu, Size is { } s ? plan with { Width = s.Width, Height = s.Height } : plan, processor, output);
                Made.Enqueue(made);
                return made;
            }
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

        /// <summary>One display and its thread, which the test turns by
        /// hand.</summary>
        private sealed class Rig : IDisposable
        {
            private static readonly Func<DisplayStream, DisplayPictures, bool> s_turn =
                typeof(DisplayStream).GetMethod("Turn", All).CreateDelegate<Func<DisplayStream, DisplayPictures, bool>>();
            private readonly DisplayStream _stream = new("");
            private readonly List<MediaSender> _senders = new();
            public readonly DisplayPictures Pictures = new("");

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

            public List<StreamViewer> Viewers => (List<StreamViewer>)Get(_stream, "_viewers");

            public StreamViewer Watch(Maker maker)
            {
                var sender = new MediaSender(new RemotePlayPictureTests.NoPath(), new MediaPlan { Video = 96, VideoExtensions = new RtpExtensions(1, 0, 0, null) }, new RateControl(8_000_000, 8_000_000));
                _senders.Add(sender);
                var viewer = new StreamViewer(sender, "640c", new StreamWish(RemotePlayQuality.Balanced, 640, 360, 60, 1), maker.Open) { Failed = maker.Told.Add };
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

        // ─────────────────────────────────────────────
        //  An encoder in trouble
        // ─────────────────────────────────────────────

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
            var maker = new Maker { Refuses = processor => processor ? null : new NotSupportedException("no H.264 encoder on this graphics card") };
            var viewer = rig.Watch(maker);
            rig.Until(() => maker.Shows != null);
            Assert.Equal(new[] { false, true }, maker.Tries);
            Assert.Equal(long.MaxValue, Get(viewer, "_tryAt"));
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
            long Away() => (long)Get(viewer, "_tryAt") - MediaClock.Now;
            rig.Until(() => maker.Shows != null);
            Assert.Equal(new[] { false, false, false, true }, maker.Tries);
            Assert.InRange(Away(), StreamViewer.FirstAway - 20 * Second, StreamViewer.FirstAway);

            Set(viewer, "_tryAt", 0L);
            rig.Until(() => Away() > 0);
            Assert.InRange(Away(), 2 * StreamViewer.FirstAway - 20 * Second, 2 * StreamViewer.FirstAway);
            Assert.Equal((5, 0), (maker.Tries.Count, Assert.Single(maker.Made).Closed));

            full = false;
            Set(viewer, "_tryAt", 0L);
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
