using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;
using PadForge.Services.RemotePlay.Watch;
using Card = PadForge.Tests.RemotePlayPictureTests.Card;
using LostCard = PadForge.Tests.RemotePlayPictureTests.LostCard;

namespace PadForge.Tests
{
    /// <summary>
    /// Another PC's pictures on their way to this one's screen. A made-up
    /// screen goes through the sending side's drawing and Windows' own encoder,
    /// and from there into the decoder. All of it works on the processor and on
    /// Windows' own software renderer, so it is the same on every PC. No window
    /// is on the screen.
    /// </summary>
    public class RemotePlayWatchPictureTests
    {
        // ─────────────────────────────────────────────
        //  A made-up screen and its stream
        // ─────────────────────────────────────────────

        /// <summary>The colors of the screen's 32 patches: black, white, the
        /// pure ones, and others.</summary>
        internal static readonly uint[] s_colors =
        [
            0x000000, 0xFFFFFF, 0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0x00FFFF, 0xFF00FF,
            0x808080, 0x400000, 0x004000, 0x000040, 0xC08040, 0x40C080, 0x8040C0, 0xE0E0E0,
            0x202020, 0x7F3010, 0x10307F, 0x307F10, 0xF0C0A0, 0xA0F0C0, 0xC0A0F0, 0x506070,
            0x0A0A0A, 0xF5F5F5, 0x991122, 0x229911, 0x112299, 0xCCAA00, 0x00CCAA, 0xAA00CC,
        ];

        /// <summary>The patches, and under them the picture's number in white
        /// and black blocks.</summary>
        internal const int NumberRows = 32, NumberBits = 8;

        private static uint[] Screen(int width, int height, int number)
        {
            var pixels = new uint[width * height];
            int patches = height - NumberRows;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    pixels[y * width + x] = 0xFF000000 | (y < patches ? s_colors[y * 4 / patches * 8 + x * 8 / width]
                        : (number >> x * NumberBits / width & 1) != 0 ? 0xFFFFFFu : 0);
            return pixels;
        }

        /// <summary>What the other PC sends of so many pictures, the first a key
        /// frame.</summary>
        internal static List<byte[]> Stream(Card card, int width, int height, int pictures)
        {
            const int Rate = 20_000_000;
            var sent = new List<byte[]>();
            nint bgra = card.Texture(width, height);
            using var encoder = new SoftwareEncoder(card.Gpu.Share(), new EncoderPlan(width, height, 60, Rate, "640c"), Rate, (bytes, _) =>
            {
                lock (sent) sent.Add(H264Headers.StartWith(bytes) ? H264Headers.Complete(bytes).ToArray() : bytes.ToArray());
            });
            bool Until(Func<bool> done) => SpinWait.SpinUntil(() => encoder.Fault != null || done(), TimeSpan.FromSeconds(20)) && encoder.Fault == null;
            for (int number = 1; number <= pictures; number++)
            {
                nint surface = 0;
                Assert.True(Until(() => (surface = encoder.Next(MediaClock.Now)) != 0), encoder.Fault);
                card.Work.Scene(card.Texture(width, height, Screen(width, height, number)), bgra, width, height, false, 1, 0);
                card.Work.ToNv12(bgra, surface, width, height);
                encoder.Submit(number, number == 1, true, MediaClock.Now);
            }
            Assert.True(Until(() => { lock (sent) return sent.Count == pictures; }), encoder.Fault);
            return sent;
        }

        /// <summary>The number of a picture as a window shows it, in any
        /// size.</summary>
        /// <param name="height">How many lines the picture had.</param>
        internal static int NumberOf(uint[] pixels, int across, int down, int height)
            => Enumerable.Range(0, NumberBits).Sum(bit => (pixels[(down - NumberRows * down / height / 2) * across + (bit * 2 + 1) * across / (2 * NumberBits)] & 0xFF) > 126 ? 1 << bit : 0);

        /// <summary>A picture's number, and how far the color farthest off is
        /// from what was on the made-up screen, of 255.</summary>
        private static (int Number, int Off) Look(Card card, WatchPicture picture)
        {
            var (width, height) = (picture.Width, picture.Height);
            byte[] planes = card.ReadPlanes(picture.Texture, width, height);
            int number = 0, off = 0;
            for (int bit = 0; bit < NumberBits; bit++)
                if (planes[(height - NumberRows / 2) * width + (bit * 2 + 1) * width / (2 * NumberBits)] > 126) number |= 1 << bit;
            for (int n = 0; n < s_colors.Length; n++)
            {
                int x = (n % 8 * 2 + 1) * width / 16, y = (n / 8 * 2 + 1) * (height - NumberRows) / 8, color = width * height + y / 2 * width + x / 2 * 2;
                // BT.709 with brightness from 16 to 235, which the stream's header names.
                double light = (planes[y * width + x] - 16) / 219.0, blue = light + 1.8556 * (planes[color] - 128) / 224, red = light + 1.5748 * (planes[color + 1] - 128) / 224;
                double green = (light - 0.2126 * red - 0.0722 * blue) / 0.7152;
                foreach (var (came, shift) in new[] { (red, 16), (green, 8), (blue, 0) })
                    off = Math.Max(off, Math.Abs((int)Math.Round(Math.Clamp(came, 0, 1) * 255) - (int)(s_colors[n] >> shift & 0xFF)));
            }
            return (number, off);
        }

        // ─────────────────────────────────────────────
        //  The decoder
        // ─────────────────────────────────────────────

        /// <summary>Every picture of the other PC comes out, in order and in the
        /// colors that were on its screen, at any size. H.264 works in squares of
        /// 16 pixels, and what it adds to a side is not part of the
        /// picture.</summary>
        [Theory]
        [InlineData(640, 360)]
        [InlineData(362, 642)]
        [InlineData(256, 128)]
        [InlineData(256, 130)]
        public void EveryPicture_ComesOutInOrderAndInItsColors(int width, int height)
        {
            using var card = new Card();
            using var decoder = new WindowsDecoder(card.Gpu, processor: true);
            using var picture = new WatchPicture();
            int number = 0;
            foreach (byte[] sent in Stream(card, width, height, 12))
            {
                Assert.True(decoder.Decode(sent, picture));
                Assert.Equal((width, height), (picture.Width, picture.Height));
                Assert.Equal(PictureColors.Bt709, picture.Colors);
                var (came, off) = Look(card, picture);
                Assert.Equal(++number, came);
                Assert.InRange(off, 0, 3);
            }
        }

        /// <summary>The other PC changes the size in the middle of the stream,
        /// for a slower network or another window. The same decoder goes
        /// on.</summary>
        [Fact]
        public void AnotherSizeInTheMiddle_ComesOutToo()
        {
            using var card = new Card();
            using var decoder = new WindowsDecoder(card.Gpu, processor: true);
            using var picture = new WatchPicture();
            foreach (var (width, height) in new[] { (640, 360), (362, 642), (640, 360) })
            {
                int number = 0;
                foreach (byte[] sent in Stream(card, width, height, 4))
                {
                    Assert.True(decoder.Decode(sent, picture));
                    Assert.Equal((width, height), (picture.Width, picture.Height));
                    var (came, off) = Look(card, picture);
                    Assert.Equal(++number, came);
                    Assert.InRange(off, 0, 3);
                }
            }
        }

        /// <summary>The colors are what the stream's header says. A PC whose
        /// encoder writes BT.601, or brightness from 0 to 255, is not shown too
        /// dark or with the wrong red.</summary>
        [Theory]
        [InlineData(6, false)]
        [InlineData(1, true)]
        [InlineData(6, true)]
        public void TheHeaderNamesTheColors(int matrix, bool whole)
        {
            using var card = new Card();
            using var decoder = new WindowsDecoder(card.Gpu, processor: true);
            using var picture = new WatchPicture();
            Assert.True(decoder.Decode(Named(Stream(card, 256, 128, 1)[0], matrix, whole), picture));
            Assert.Equal((matrix == 6 ? PictureColors.Bt601 : PictureColors.Bt709) with { Whole = whole }, picture.Colors);
        }

        /// <summary>A key frame with other colors in its header, which are three
        /// numbers after the range (ITU-T H.264, E.1.1).</summary>
        private static byte[] Named(byte[] key, int matrix, bool whole)
        {
            const string Bt709 = "1101" + "0" + "1" + "00000001" + "00000001" + "00000001";
            string bits = string.Concat(key.Select(b => Convert.ToString(b, 2).PadLeft(8, '0')));
            int at = bits.IndexOf(Bt709, StringComparison.Ordinal);
            Assert.True(at >= 0);
            bits = bits[..(at + 4)] + (whole ? "1" : "0") + bits[(at + 5)..(at + 22)] + Convert.ToString(matrix, 2).PadLeft(8, '0') + bits[(at + 30)..];
            return Enumerable.Range(0, key.Length).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        }

        /// <summary>A program that never rests does not hold up the first
        /// picture, because the decoder starts ahead of it. After that the
        /// thread has its own priority again, also when the start
        /// fails.</summary>
        [Theory]
        [InlineData(ThreadPriority.Highest, 2, false)]
        [InlineData(ThreadPriority.Highest, 2, true)]
        [InlineData(ThreadPriority.Normal, 0, false)]
        public void TheDecoder_StartsAheadOfOtherPrograms(ThreadPriority own, int forWindows, bool fails)
        {
            const int TimeCritical = 15;
            var seen = new List<int>();
            Exception came = null;
            var thread = new Thread(() =>
            {
                seen.Add(GetThreadPriority(GetCurrentThread()));
                came = Record.Exception(() => WindowsDecoder.Ahead(() =>
                {
                    seen.Add(GetThreadPriority(GetCurrentThread()));
                    if (fails) throw new InvalidOperationException();
                }));
                seen.Add(GetThreadPriority(GetCurrentThread()));
            }) { Priority = own };
            thread.Start();
            thread.Join();
            Assert.Equal([forWindows, TimeCritical, forWindows], seen);
            Assert.Equal(fails, came is InvalidOperationException);
        }

        [DllImport("kernel32.dll")]
        private static extern nint GetCurrentThread();

        [DllImport("kernel32.dll")]
        private static extern int GetThreadPriority(nint thread);

        // ─────────────────────────────────────────────
        //  The card, and then the processor
        // ─────────────────────────────────────────────

        /// <summary>HEVC goes to the graphics card's own decoder, which the software
        /// renderer has none of. H.264 goes to Windows' own.</summary>
        [Fact]
        public void EachCodec_HasItsDecoder()
        {
            using var gpu = Card.Renderer();
            var none = Assert.Throws<NotSupportedException>(() => WatchDecoder.Make(gpu, PictureCodec.Hevc, false));
            Assert.Equal("the graphics card decodes no video", none.Message);
            using var decoder = WatchDecoder.Make(gpu, PictureCodec.H264, true);
            Assert.IsType<WindowsDecoder>(decoder);
        }

        /// <summary>Counts what is asked of it and does what the test
        /// says.</summary>
        private sealed class MadeUpDecoder(Func<byte, bool> decode, Action closing = null) : IPictureDecoder
        {
            public bool Gone;
            public bool Ten { get; init; }
            public bool Decode(ReadOnlySpan<byte> bytes, WatchPicture into) => decode(bytes[0]);
            public void Dispose()
            {
                closing?.Invoke();
                Gone = true;
            }
        }

        /// <summary>A PC without a graphics driver, or with a card that has no
        /// decoder, shows the other PC all the same.</summary>
        [Fact]
        public void WithoutADecoderOnTheCard_TheProcessorDecodes()
        {
            using var card = new Card();
            using var decoder = new WatchDecoder(() => { });
            using var picture = new WatchPicture();
            decoder.Use(card.Gpu);
            decoder.Prepare(0);
            Assert.True(decoder.OnProcessor);
            int number = 0;
            foreach (byte[] sent in Stream(card, 640, 360, 4))
            {
                Assert.True(decoder.Decode(sent, PictureCodec.H264, number == 0, picture, 0));
                Assert.Equal(++number, Look(card, picture).Number);
            }
        }

        /// <summary>When the card fails in the middle, the other PC is asked for
        /// a key frame, and nothing is decoded before it comes. The second time
        /// the processor takes over.</summary>
        [Fact]
        public void ACardThatFailsTwice_IsLeftForTheProcessor()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            var opened = new List<(bool Processor, MadeUpDecoder Decoder)>();
            int asked = 0;
            using var decoder = new WatchDecoder(() => asked++, (_, _, processor) =>
            {
                var made = new MadeUpDecoder(b => b != 0xFF || processor ? true : throw new InvalidOperationException("ProcessOutput 0x887A0005"));
                opened.Add((processor, made));
                return made;
            });
            decoder.Use(card.Gpu);
            asked = 0;

            Assert.True(decoder.Decode([1], PictureCodec.H264, true, picture, 1));
            Assert.True(decoder.Decode([2], PictureCodec.H264, false, picture, 2));
            Assert.False(decoder.Decode([0xFF], PictureCodec.H264, false, picture, 3));
            Assert.Equal(1, asked);
            Assert.True(opened[0].Decoder.Gone);
            Assert.False(decoder.Decode([4], PictureCodec.H264, false, picture, 4));
            Assert.Single(opened);
            Assert.True(decoder.Decode([5], PictureCodec.H264, true, picture, 5));
            Assert.False(decoder.OnProcessor);

            Assert.False(decoder.Decode([0xFF], PictureCodec.H264, false, picture, 6));
            Assert.True(decoder.OnProcessor);
            Assert.True(decoder.Decode([7], PictureCodec.H264, true, picture, 7));
            Assert.True(decoder.Decode([0xFF], PictureCodec.H264, false, picture, 8));
            Assert.Equal([false, false, true], opened.Select(o => o.Processor));
            Assert.Equal(2, asked);
            Assert.False(decoder.Failed);
        }

        /// <summary>The window became larger than the pictures an older card
        /// decodes. The processor goes on with the same key frame, because a
        /// screen that stands still may send nothing after it. What the card did
        /// wrong before does not count against the processor.</summary>
        [Fact]
        public void APictureTooLargeForTheCard_IsDecodedByTheProcessor()
        {
            const byte Broken = 0xFF, Large = 100;
            using var card = new Card();
            using var picture = new WatchPicture();
            var opened = new List<(bool Processor, MadeUpDecoder Decoder)>();
            int asked = 0;
            using var decoder = new WatchDecoder(() => asked++, (_, _, processor) =>
            {
                Assert.All(opened, o => Assert.True(o.Decoder.Gone));
                var made = new MadeUpDecoder(b => b == Broken ? throw new InvalidOperationException()
                    : b == Large && !processor ? throw new NotSupportedException("no decoder for 2560x1440") : true);
                opened.Add((processor, made));
                return made;
            });
            decoder.Use(card.Gpu);
            Assert.False(decoder.Decode([Broken], PictureCodec.H264, true, picture, 1));
            Assert.True(decoder.Decode([1], PictureCodec.H264, true, picture, 2));
            asked = 0;
            Assert.True(decoder.Decode([Large], PictureCodec.H264, true, picture, 3));
            Assert.True(decoder.Decode([Large], PictureCodec.H264, false, picture, 4));
            Assert.Equal((true, 0), (decoder.OnProcessor, asked));
            Assert.False(decoder.Decode([Broken], PictureCodec.H264, false, picture, 5));
            Assert.True(decoder.Decode([Large], PictureCodec.H264, true, picture, 6));
            Assert.Equal([false, false, true, true], opened.Select(o => o.Processor));
        }

        /// <summary>A card that fails once in a while, such as at a new driver,
        /// keeps its decoder.</summary>
        [Fact]
        public void ACardThatFailsOnceInAWhile_IsKept()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            using var decoder = new WatchDecoder(() => { }, (_, _, _) => new MadeUpDecoder(b => b != 0xFF ? true : throw new InvalidOperationException()));
            decoder.Use(card.Gpu);
            for (long now = 1; now < 20 * WatchDecoder.TroubleLife; now += WatchDecoder.TroubleLife + 1)
            {
                Assert.True(decoder.Decode([1], PictureCodec.H264, true, picture, now));
                Assert.False(decoder.Decode([0xFF], PictureCodec.H264, false, picture, now));
            }
            Assert.False(decoder.OnProcessor);
        }

        /// <summary>The driver is updated, or a game makes it crash again and
        /// again. The other PC's next key frames can be here before the graphics
        /// card is back. No decoder was at fault, so the card decodes again
        /// afterward.</summary>
        [Fact]
        public void ADriverThatStartsAgain_KeepsTheCard()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            using var decoder = new WatchDecoder(() => { }, (gpu, _, _) =>
            {
                void Work() { if (gpu.Ended) throw new InvalidOperationException("0x887A0005"); }
                Work();
                return new MadeUpDecoder(_ => { Work(); return true; });
            }, _ => default);
            int now = 0;
            for (int time = 0; time < 3; time++)
            {
                using var before = new LostCard(card.Gpu);
                decoder.Use(before.Gpu);
                Assert.True(decoder.Decode([1], PictureCodec.H264, true, picture, ++now));
                before.Lost = true;
                for (int i = 0; i < 6; i++) Assert.False(decoder.Decode([1], PictureCodec.H264, true, picture, ++now));
            }
            decoder.Use(card.Gpu);
            Assert.True(decoder.Decode([1], PictureCodec.H264, true, picture, ++now));
            Assert.Equal((false, false), (decoder.OnProcessor, decoder.Failed));
        }

        /// <summary>When neither way works, the watch says so and tries no
        /// more. Nothing is asked of the other PC from then on.</summary>
        [Fact]
        public void WhenTheProcessorFailsToo_ItIsOver()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            int asked = 0, opened = 0;
            using var decoder = new WatchDecoder(() => asked++, (_, _, processor) =>
            {
                opened++;
                return processor ? new MadeUpDecoder(_ => throw new InvalidOperationException("ProcessInput")) : throw new InvalidOperationException("none");
            });
            decoder.Use(card.Gpu);
            Assert.False(decoder.Decode([1], PictureCodec.H264, true, picture, 1));
            Assert.False(decoder.Failed);
            Assert.False(decoder.Decode([2], PictureCodec.H264, true, picture, 2));
            Assert.True(decoder.Failed);
            (asked, opened) = (0, 0);
            Assert.False(decoder.Decode([3], PictureCodec.H264, true, picture, 3));
            Assert.Equal((0, 0), (asked, opened));
        }

        /// <summary>A decoder that takes every picture and gives none back
        /// reports no error, and the user would look at a black window. Windows'
        /// own does so for eight pictures when a graphics card fails it, and
        /// gives wrong ones after that. None of them is shown.</summary>
        [Fact]
        public void ADecoderThatStaysSilent_IsLeft()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            using var decoder = new WatchDecoder(() => { }, (_, _, processor) =>
            {
                int taken = 0;
                return new MadeUpDecoder(_ => processor || ++taken > 8);
            });
            decoder.Use(card.Gpu);
            int given = 0;
            while (!decoder.Decode([1], PictureCodec.H264, true, picture, 1)) Assert.InRange(++given, 1, 2 * (WatchDecoder.MostSilent + 1));
            Assert.True(decoder.OnProcessor);
        }

        // ─────────────────────────────────────────────
        //  HEVC, and then H.264
        // ─────────────────────────────────────────────

        /// <summary>What the made-up graphics card takes in HEVC.</summary>
        private static readonly LinkCodec s_hevc = new(PictureCodec.Hevc, 4096, 2304);

        /// <summary>A decoder for HEVC that gives nothing for its pictures is left
        /// as well, and the other PC is asked for H.264.</summary>
        [Fact]
        public void HevcThatStaysSilent_IsLeftForH264()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            int taken = 0;
            using var decoder = new WatchDecoder(() => { }, (_, codec, _) => new MadeUpDecoder(_ => codec == PictureCodec.H264 || ++taken > 8), _ => s_hevc);
            decoder.Use(card.Gpu);
            for (int n = 1; n <= WatchDecoder.MostSilent + 1; n++)
            {
                Assert.Equal(s_hevc, decoder.Hevc);
                Assert.False(decoder.Decode([1], PictureCodec.Hevc, true, picture, n));
            }
            Assert.Equal(default, decoder.Hevc);
            Assert.True(decoder.Decode([1], PictureCodec.H264, true, picture, 10));
            Assert.False(decoder.OnProcessor);
        }

        /// <summary>HEVC is left at a failure, because the other PC has H.264 for
        /// this one. It is not asked for a key frame in HEVC before that. What it
        /// had sent in HEVC until it heard of it is passed over. The card is not
        /// left for the processor by this, and the next device of the same card
        /// knows about it.</summary>
        [Fact]
        public void HevcThatFails_IsLeftForH264()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            var opened = new List<(PictureCodec Codec, bool Processor, MadeUpDecoder Decoder)>();
            int asked = 0, looked = 0;
            using var decoder = new WatchDecoder(() => asked++, (_, codec, processor) =>
            {
                var made = new MadeUpDecoder(b => b != 0xFF ? true : throw new InvalidOperationException("SubmitDecoderBuffers 0x80004005"));
                opened.Add((codec, processor, made));
                return made;
            }, _ =>
            {
                looked++;
                return s_hevc;
            });
            decoder.Use(card.Gpu);
            Assert.Equal(s_hevc, decoder.Hevc);
            asked = 0;

            Assert.True(decoder.Decode([1], PictureCodec.Hevc, true, picture, 1));
            Assert.True(decoder.Decode([2], PictureCodec.Hevc, false, picture, 2));
            Assert.False(decoder.Decode([0xFF], PictureCodec.Hevc, false, picture, 3));
            Assert.Equal(default, decoder.Hevc);
            Assert.True(opened[0].Decoder.Gone);
            Assert.False(decoder.Decode([4], PictureCodec.Hevc, false, picture, 4));
            Assert.False(decoder.Decode([5], PictureCodec.Hevc, true, picture, 5));
            Assert.True(decoder.Decode([6], PictureCodec.H264, true, picture, 6));
            Assert.True(decoder.Decode([7], PictureCodec.H264, false, picture, 7));
            Assert.Equal([(PictureCodec.Hevc, false), (PictureCodec.H264, false)], opened.Select(o => (o.Codec, o.Processor)));
            Assert.Equal((0, false, false), (asked, decoder.OnProcessor, decoder.Failed));

            decoder.Use(card.Gpu);
            decoder.Prepare(8);
            Assert.Equal(default, decoder.Hevc);
            Assert.Equal((3, PictureCodec.H264, 1), (opened.Count, opened[^1].Codec, looked));
        }

        /// <summary>Opens made-up decoders and keeps them all. The byte 0xFF is
        /// a picture they fail at.</summary>
        private static WatchDecoder Decoder(List<(PictureCodec Codec, bool Processor, MadeUpDecoder Decoder)> opened, Func<StreamGpu, LinkCodec> most = null)
            => new(() => { }, (_, codec, processor) =>
            {
                var made = new MadeUpDecoder(b => b != 0xFF ? true : throw new InvalidOperationException("SubmitDecoderBuffers 0x80004005"));
                opened.Add((codec, processor, made));
                return made;
            }, most ?? (_ => s_hevc));

        /// <summary>The other PC may have no encoder for HEVC. The decoder for
        /// H.264 takes a tenth of a second to open, so it is there as well when the
        /// first picture comes, in either codec. The one that is not needed goes
        /// after that. On another device in the middle of a watch in HEVC only that
        /// decoder opens.</summary>
        [Theory]
        [InlineData(PictureCodec.Hevc)]
        [InlineData(PictureCodec.H264)]
        public void BothDecoders_AreOpenAheadOfTheFirstPicture(PictureCodec comes)
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            var opened = new List<(PictureCodec Codec, bool Processor, MadeUpDecoder Decoder)>();
            var decoder = Decoder(opened);
            decoder.Use(card.Gpu);
            decoder.Prepare(1);
            Assert.Equal([(PictureCodec.Hevc, false), (PictureCodec.H264, false)], opened.Select(o => (o.Codec, o.Processor)));
            decoder.Prepare(2);
            Assert.All(opened, o => Assert.False(o.Decoder.Gone));

            Assert.True(decoder.Decode([1], comes, true, picture, 3));
            decoder.Prepare(4);
            Assert.True(decoder.Decode([2], comes, false, picture, 5));
            Assert.Equal([comes != PictureCodec.Hevc, comes != PictureCodec.H264], opened.Select(o => o.Decoder.Gone));

            decoder.Use(card.Gpu);
            decoder.Prepare(6);
            Assert.Equal(comes == PictureCodec.Hevc ? 3 : 4, opened.Count);
            decoder.Dispose();
            Assert.All(opened, o => Assert.True(o.Decoder.Gone));
        }

        /// <summary>HEVC fails, and the other PC's H.264 is on its way. The decoder
        /// for that is open when it comes. It is the one that was opened ahead when
        /// HEVC failed at its first picture, and another one later.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WhenHevcFails_TheDecoderForH264IsOpenAhead(bool atTheFirst)
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            var opened = new List<(PictureCodec Codec, bool Processor, MadeUpDecoder Decoder)>();
            using var decoder = Decoder(opened);
            decoder.Use(card.Gpu);
            decoder.Prepare(1);
            if (!atTheFirst)
            {
                Assert.True(decoder.Decode([1], PictureCodec.Hevc, true, picture, 2));
                decoder.Prepare(3);
            }
            Assert.False(decoder.Decode([0xFF], PictureCodec.Hevc, atTheFirst, picture, 4));
            decoder.Prepare(5);
            Assert.Equal(Enumerable.Repeat(PictureCodec.H264, atTheFirst ? 1 : 2).Prepend(PictureCodec.Hevc), opened.Select(o => o.Codec));
            Assert.Equal((true, false), (opened[0].Decoder.Gone, opened[^1].Decoder.Gone));
            int count = opened.Count;
            Assert.True(decoder.Decode([6], PictureCodec.H264, true, picture, 6));
            Assert.Equal((count, false), (opened.Count, decoder.OnProcessor));
        }

        /// <summary>HEVC fails in the middle of a watch, and the window comes to
        /// another card before the first picture in H.264. That card may get either
        /// codec, so both decoders are opened ahead again.</summary>
        [Fact]
        public void AnotherCardAfterAFailure_HasBothDecoders()
        {
            using var card = new Card();
            using var other = new LostCard(card.Gpu, card.Gpu.Luid + 1);
            using var picture = new WatchPicture();
            var opened = new List<(PictureCodec Codec, bool Processor, MadeUpDecoder Decoder)>();
            using var decoder = Decoder(opened);
            decoder.Use(card.Gpu);
            Assert.True(decoder.Decode([1], PictureCodec.Hevc, true, picture, 1));
            Assert.False(decoder.Decode([0xFF], PictureCodec.Hevc, false, picture, 2));
            opened.Clear();
            decoder.Use(other.Gpu);
            decoder.Prepare(3);
            Assert.Equal([PictureCodec.Hevc, PictureCodec.H264], opened.Select(o => o.Codec));
        }

        /// <summary>The card has no decoder for H.264, so the processor's is at work
        /// when something else hangs the card. That is no trouble of a decoder, and
        /// the first one of the processor's is forgiven as ever.</summary>
        [Fact]
        public void ACardThatOnlyDraws_CountsForNoTrouble()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            using var decoder = new WatchDecoder(() => { }, (_, _, processor) => processor
                ? new MadeUpDecoder(b => b != 0xFF ? true : throw new InvalidOperationException("ProcessOutput 0x80004005"))
                : throw new NotSupportedException("none"), _ => default);
            using (var device = new LostCard(card.Gpu) { By = StreamGpu.CardHung })
            {
                decoder.Use(device.Gpu);
                decoder.Prepare(1);
                Assert.True(decoder.OnProcessor);
                device.Lost = true;
                decoder.Dispose();
            }
            decoder.Use(card.Gpu);
            Assert.False(decoder.Decode([0xFF], PictureCodec.H264, true, picture, 2));
            Assert.False(decoder.Failed);
            Assert.True(decoder.Decode([1], PictureCodec.H264, true, picture, 3));
        }

        /// <summary>The graphics card decodes HEVC and has no decoder for H.264. The
        /// processor's is opened ahead then, and HEVC stays with the card. An N
        /// edition of Windows has no decoder for H.264 at all, and HEVC is decoded
        /// there all the same.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ACardWithoutADecoderForH264_KeepsHevc(bool processors)
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            var opened = new List<(PictureCodec Codec, bool Processor)>();
            var hevc = new MadeUpDecoder(_ => true);
            using var decoder = new WatchDecoder(() => { }, (_, codec, processor) =>
            {
                if (codec == PictureCodec.H264 && !(processor && processors)) throw new NotSupportedException("none");
                opened.Add((codec, processor));
                return codec == PictureCodec.Hevc ? hevc : new MadeUpDecoder(_ => true);
            }, _ => s_hevc);
            decoder.Use(card.Gpu);
            decoder.Prepare(1);
            var ahead = new[] { (PictureCodec.Hevc, false), (PictureCodec.H264, true) };
            Assert.Equal(processors ? ahead : ahead[..1], opened);
            Assert.True(decoder.Decode([1], PictureCodec.Hevc, true, picture, 2));
            Assert.Equal((processors ? 2 : 1, false, false, s_hevc), (opened.Count, hevc.Gone, decoder.Failed, decoder.Hevc));
        }

        /// <summary>The card's decoder for HEVC failed, which may have been a
        /// matter of a moment. HEVC is asked for again after a minute, and after two
        /// when it fails again. The third failure is the last. The picture goes on
        /// in H.264 meanwhile, also on another device of that card. Another card
        /// begins anew.</summary>
        [Fact]
        public void HevcThatFailed_IsAskedForAgain()
        {
            using var card = new Card();
            using var other = new LostCard(card.Gpu, card.Gpu.Luid + 1);
            using var picture = new WatchPicture();
            var opened = new List<(PictureCodec Codec, bool Processor, MadeUpDecoder Decoder)>();
            int looked = 0;
            LinkCodec all = s_hevc, none = default;
            using var decoder = Decoder(opened, _ => { looked++; return all; });
            decoder.Use(card.Gpu);
            long now = 1;
            for (int time = 1; time <= 3; time++)
            {
                Assert.True(decoder.Decode([1], PictureCodec.Hevc, true, picture, now));
                Assert.False(decoder.Decode([0xFF], PictureCodec.Hevc, false, picture, now));
                Assert.Equal((none, time), (decoder.Hevc, looked));
                Assert.True(decoder.Decode([2], PictureCodec.H264, true, picture, now));
                if (time == 2) decoder.Use(card.Gpu);
                long due = now + time * 60 * MediaClock.Second;
                decoder.Prepare(due - 1);
                Assert.Equal(none, decoder.Hevc);
                decoder.Prepare(due);
                Assert.Equal((time < 3 ? all : none, time < 3 ? time + 1 : 3), (decoder.Hevc, looked));
                now = due;
            }
            decoder.Prepare(now + 24 * 3600 * MediaClock.Second);
            Assert.Equal((none, 3), (decoder.Hevc, looked));

            decoder.Use(other.Gpu);
            Assert.Equal((all, 4), (decoder.Hevc, looked));
            Assert.False(decoder.Decode([0xFF], PictureCodec.Hevc, true, picture, now));
            now += 60 * MediaClock.Second;
            decoder.Prepare(now);
            Assert.Equal((all, 5), (decoder.Hevc, looked));
            // The next card comes before the second try is due, and is asked once.
            Assert.False(decoder.Decode([0xFF], PictureCodec.Hevc, true, picture, now));
            decoder.Use(card.Gpu);
            decoder.Prepare(now + 24 * 3600 * MediaClock.Second);
            Assert.Equal((all, 6), (decoder.Hevc, looked));
        }

        /// <summary>A card that fails at 10 bits keeps HEVC, and the other PC is
        /// asked for 8 bits when the minute is over. So it is too when the card has no
        /// decoder for them after all. Another card begins anew. A stream that is
        /// broken says nothing about the card.</summary>
        [Theory]
        [InlineData(true, null, true, false)]
        [InlineData(true, "none", true, false)]
        [InlineData(true, "broken", true, true)]
        [InlineData(false, null, true, true)]
        [InlineData(false, "none", false, false)]
        public void ACardThatFailsInTenBits_IsAskedForEight(bool ten, string what, bool comesBack, bool inTen)
        {
            var most = s_hevc with { Hdr = true };
            using var card = new Card();
            using var other = new LostCard(card.Gpu, card.Gpu.Luid + 1);
            using var picture = new WatchPicture();
            using var decoder = new WatchDecoder(() => { }, (_, codec, _) => new MadeUpDecoder(_ => codec == PictureCodec.H264 ? true
                : throw (what switch { "none" => new NotSupportedException(what), "broken" => new InvalidDataException(what), _ => new InvalidOperationException("0x80070057") }))
                { Ten = ten }, _ => most);
            decoder.Use(card.Gpu);
            Assert.Equal(most, decoder.Hevc);
            for (int i = 0; i <= WatchDecoder.MostSilent && decoder.Hevc != default; i++) Assert.False(decoder.Decode([1], PictureCodec.Hevc, true, picture, 1));
            Assert.Equal(default, decoder.Hevc);
            Assert.True(decoder.Decode([1], PictureCodec.H264, true, picture, 2));
            decoder.Prepare(1 + 60 * MediaClock.Second);
            Assert.Equal(comesBack ? most with { Hdr = inTen } : default, decoder.Hevc);
            decoder.Use(other.Gpu);
            Assert.Equal(most, decoder.Hevc);
        }

        /// <summary>The minute is over while the driver starts again. The device that
        /// has ended is not asked about HEVC, nor is one that the player has let go
        /// of. The next one is, also when the former one ended while it was
        /// asked.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ADeviceThatHasEnded_IsNotAskedForHevc(bool meanwhile)
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            var opened = new List<(PictureCodec Codec, bool Processor, MadeUpDecoder Decoder)>();
            int looked = 0;
            Action asks = null;
            using var decoder = Decoder(opened, gpu =>
            {
                looked++;
                asks?.Invoke();
                return gpu.Ended ? default : s_hevc;
            });
            decoder.Prepare(long.MaxValue - 1);
            long due = 1 + 60 * MediaClock.Second;
            using (var before = new LostCard(card.Gpu))
            {
                decoder.Use(before.Gpu);
                Assert.False(decoder.Decode([0xFF], PictureCodec.Hevc, true, picture, 1));
                if (meanwhile) asks = () => before.Lost = true;
                else before.Lost = true;
                decoder.Prepare(due);
                decoder.Dispose();
                before.Gpu.Dispose();
                decoder.Prepare(due);
                Assert.Equal((meanwhile ? 2 : 1, default), (looked, decoder.Hevc));
            }
            asks = null;
            decoder.Use(card.Gpu);
            decoder.Prepare(due);
            Assert.Equal((meanwhile ? 3 : 2, s_hevc), (looked, decoder.Hevc));
        }

        /// <summary>Each card is asked for itself what it takes in HEVC, and the log
        /// has it. A device that ended meanwhile says nothing about its card. The log
        /// has no word of it, and the next device of that card is asked
        /// again.</summary>
        [Fact]
        public void EachCard_IsAskedForItself()
        {
            const string Gone = "26.21.14.4001", Works = "26.21.14.4002"; // no other test has these
            static (uint, uint, Version) With(string driver) => (StreamGpu.Nvidia, 0x1C03, Version.Parse(driver));
            using var card = new Card();
            using LostCard first = new(card.Gpu, 1), gone = new(card.Gpu, 2) { Lost = true, Card = With(Gone) }, second = new(card.Gpu, 2) { Card = With(Works) };
            LinkCodec takes = default;
            var asked = new List<StreamGpu>();
            using var decoder = Decoder(new(), gpu => { asked.Add(gpu); return takes; });
            foreach (var device in new[] { first, first, gone, second }) decoder.Use(device.Gpu);
            Assert.Equal(new[] { first.Gpu, gone.Gpu, second.Gpu }, asked);
            string log = PadForge.Engine.SdlDiagLog.Snapshot();
            Assert.Equal((false, true), (log.Contains(Gone), log.Contains(Works)));

            takes = s_hevc;
            decoder.Use(second.Gpu);
            Assert.Equal(default, decoder.Hevc);
            decoder.Use(first.Gpu);
            Assert.Equal(s_hevc, decoder.Hevc);
        }

        /// <summary>A card whose HEVC decoder does not even open is no reason to
        /// show nothing. When the card has none, it is not asked again.</summary>
        [Fact]
        public void HevcThatDoesNotOpen_IsLeftForH264()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            using var decoder = new WatchDecoder(() => { }, (_, codec, _) => codec == PictureCodec.Hevc ? throw new NotSupportedException("none") : new MadeUpDecoder(_ => true), _ => s_hevc);
            decoder.Use(card.Gpu);
            Assert.Equal(s_hevc, decoder.Hevc);
            decoder.Prepare(0);
            Assert.Equal(default, decoder.Hevc);
            Assert.False(decoder.Decode([1], PictureCodec.Hevc, true, picture, 1));
            Assert.True(decoder.Decode([2], PictureCodec.H264, true, picture, 2));
            Assert.Equal((false, false), (decoder.OnProcessor, decoder.Failed));
            decoder.Prepare(3600 * MediaClock.Second);
            Assert.Equal(default, decoder.Hevc);
        }

        /// <summary>The window came to a graphics card that decodes smaller
        /// pictures than the one before. The key frame that was asked for at once
        /// still has the old size. That is no fault of the card, so HEVC goes on
        /// with the next key frame, and nothing is decoded before it. A PC that
        /// never sends a smaller one is asked for H.264.</summary>
        [Theory]
        [InlineData(1, true)]
        [InlineData(WatchDecoder.MostSilent, true)]
        [InlineData(WatchDecoder.MostSilent + 1, false)]
        public void APictureTooLargeForTheNextCard_IsNoFaultOfIt(int large, bool goesOn)
        {
            const byte Large = 100;
            using var card = new Card();
            using var picture = new WatchPicture();
            int asked = 0;
            using var decoder = new WatchDecoder(() => asked++, (_, _, _) => new MadeUpDecoder(b => b != Large ? true : throw new NotSupportedException("no HEVC decoder for 7680x4320")), _ => s_hevc);
            decoder.Use(card.Gpu);
            asked = 0;
            for (int n = 1; n <= large; n++)
            {
                Assert.False(decoder.Decode([Large], PictureCodec.Hevc, true, picture, n));
                Assert.False(decoder.Decode([1], PictureCodec.Hevc, false, picture, n));
            }
            Assert.Equal((goesOn ? large : WatchDecoder.MostSilent, goesOn ? s_hevc : default), (asked, decoder.Hevc));
            Assert.Equal(goesOn, decoder.Decode([1], PictureCodec.Hevc, true, picture, large + 1));
            Assert.Equal(goesOn, decoder.Decode([1], PictureCodec.Hevc, false, picture, large + 2));
            Assert.Equal((false, false), (decoder.OnProcessor, decoder.Failed));
        }

        /// <summary>The other PC goes from one codec to the other and back, as
        /// when its encoder for HEVC failed for a while. Each comes with a key
        /// frame, has a decoder of its own, and the former one is gone by
        /// then.</summary>
        [Fact]
        public void AnotherCodec_HasAnotherDecoder()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            var opened = new List<(PictureCodec Codec, MadeUpDecoder Decoder)>();
            int asked = 0;
            using var decoder = new WatchDecoder(() => asked++, (_, codec, _) =>
            {
                Assert.All(opened, o => Assert.True(o.Decoder.Gone));
                var made = new MadeUpDecoder(_ => true);
                opened.Add((codec, made));
                return made;
            }, _ => s_hevc);
            decoder.Use(card.Gpu);
            asked = 0;
            int now = 0;
            foreach (var codec in new[] { PictureCodec.Hevc, PictureCodec.H264, PictureCodec.Hevc })
            {
                Assert.True(decoder.Decode([1], codec, true, picture, ++now));
                Assert.True(decoder.Decode([2], codec, false, picture, ++now));
            }
            Assert.Equal([PictureCodec.Hevc, PictureCodec.H264, PictureCodec.Hevc], opened.Select(o => o.Codec));
            Assert.Equal((0, s_hevc), (asked, decoder.Hevc));
        }

        /// <summary>A driver that starts again was not at fault, so the card is
        /// still asked for HEVC afterward.</summary>
        [Fact]
        public void ADriverThatStartsAgain_KeepsHevc()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            using var decoder = new WatchDecoder(() => { }, (gpu, _, _) => new MadeUpDecoder(_ => gpu.Ended ? throw new InvalidOperationException("0x887A0005") : true), _ => s_hevc);
            using (var before = new LostCard(card.Gpu))
            {
                decoder.Use(before.Gpu);
                Assert.True(decoder.Decode([1], PictureCodec.Hevc, true, picture, 2));
                before.Lost = true;
                Assert.False(decoder.Decode([2], PictureCodec.Hevc, false, picture, 3));
                Assert.False(decoder.Decode([3], PictureCodec.Hevc, true, picture, 4));
            }
            decoder.Use(card.Gpu);
            Assert.Equal(s_hevc, decoder.Hevc);
            Assert.True(decoder.Decode([1], PictureCodec.Hevc, true, picture, 6));
        }

        /// <summary>A decoder that hangs the card has the driver end the device
        /// two seconds later, and on the next device it does so again. Once a
        /// minute is forgiven. At the second time within one the other PC is asked
        /// for H.264, and a card that hangs in that too is left for the processor.
        /// A driver that was updated and a card that another program hung have
        /// nothing to do with the decoder.</summary>
        [Theory]
        [InlineData(0x887A0006, true)]  // DXGI_ERROR_DEVICE_HUNG
        [InlineData(0x887A0020, true)]  // DXGI_ERROR_DRIVER_INTERNAL_ERROR
        [InlineData(0x887A0005, false)] // DXGI_ERROR_DEVICE_REMOVED
        [InlineData(0x887A0007, false)] // DXGI_ERROR_DEVICE_RESET
        public void ADecoderThatHangsTheCardTwice_IsLeft(uint reason, bool atFault)
        {
            LinkCodec all = s_hevc, left = atFault ? default : all;
            using var card = new Card();
            using var picture = new WatchPicture();
            using var decoder = new WatchDecoder(() => { }, (gpu, _, _) => new MadeUpDecoder(_ => gpu.Ended ? throw new InvalidOperationException("0x887A0005") : true), _ => all);
            long now = 0;
            // The player finds the device gone and lets go of everything. The decoder may have found it first, with its next picture. Then the key frame
            // that it asked for may come ahead of the player's look too. All of that is one hang.
            void Hang(PictureCodec codec, bool withANextPicture)
            {
                using var device = new LostCard(card.Gpu) { By = unchecked((int)reason) };
                decoder.Use(device.Gpu);
                Assert.True(decoder.Decode([1], codec, true, picture, now += 3 * MediaClock.Second));
                device.Lost = true;
                if (withANextPicture)
                {
                    Assert.False(decoder.Decode([2], codec, false, picture, now + 1));
                    Assert.False(decoder.Decode([3], codec, true, picture, now + 2));
                }
                decoder.Dispose();
            }

            Hang(PictureCodec.Hevc, withANextPicture: true);
            Assert.Equal(all, decoder.Hevc);
            now += WatchDecoder.TroubleLife;
            Hang(PictureCodec.Hevc, withANextPicture: false);
            Assert.Equal(all, decoder.Hevc);
            Hang(PictureCodec.Hevc, withANextPicture: true);
            Assert.Equal((left, false), (decoder.Hevc, decoder.OnProcessor));

            Hang(PictureCodec.H264, withANextPicture: true);
            Assert.False(decoder.OnProcessor);
            Hang(PictureCodec.H264, withANextPicture: false);
            Assert.Equal((left, atFault), (decoder.Hevc, decoder.OnProcessor));
            // From here on the card only draws, and the processor's decoder has no part in what happens to it.
            for (int i = 0; i < 3; i++) Hang(PictureCodec.H264, withANextPicture: i > 0);
            Assert.Equal((atFault, false), (decoder.OnProcessor, decoder.Failed));
        }

        /// <summary>The processor decodes H.264 already, because the card has no
        /// decoder for that, and HEVC hangs the card. The good pictures in HEVC
        /// between two hangs say nothing about it, so it is left at the second time.
        /// The same goes for a card that hangs before the first picture. That card
        /// is not asked for HEVC again.</summary>
        [Theory]
        [InlineData(3)]
        [InlineData(0)]
        public void HevcThatHangsTheCard_IsLeftAlsoBesideTheProcessor(int pictures)
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            using var decoder = new WatchDecoder(() => { }, (gpu, codec, processor) => codec == PictureCodec.H264 && !processor ? throw new NotSupportedException("none")
                : new MadeUpDecoder(_ => gpu.Ended ? throw new InvalidOperationException("0x887A0005") : true), _ => s_hevc);
            for (int time = 1; time <= 2; time++)
            {
                using var device = new LostCard(card.Gpu) { By = StreamGpu.CardHung };
                decoder.Use(device.Gpu);
                decoder.Prepare(time);
                Assert.Equal((true, s_hevc), (decoder.OnProcessor, decoder.Hevc));
                for (int n = 0; n < pictures; n++) Assert.True(decoder.Decode([1], PictureCodec.Hevc, n == 0, picture, time));
                device.Lost = true;
                decoder.Dispose();
            }
            Assert.Equal(default, decoder.Hevc);
            decoder.Use(card.Gpu);
            decoder.Prepare(24 * 3600 * MediaClock.Second);
            Assert.Equal(default, decoder.Hevc);
        }

        /// <summary>The card decodes HEVC, and its decoder for H.264 hangs it when it
        /// opens. The one that is opened ahead does so once. HEVC had no part in that
        /// and goes on alone on the next devices. When the other PC sends H.264 after
        /// all, the second hang leaves that for the processor, and HEVC
        /// stays.</summary>
        [Fact]
        public void H264ThatHangsTheCard_CostsNoHevc()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            LostCard device = null;
            int hangs = 0;
            using var decoder = new WatchDecoder(() => { }, (_, codec, processor) =>
            {
                if (codec == PictureCodec.Hevc || processor) return new MadeUpDecoder(_ => true);
                hangs++;
                device.Lost = true;
                throw new InvalidOperationException("SetOutputType 0x887A0005");
            }, _ => s_hevc);
            for (int time = 1; time <= 4; time++)
            {
                using (device = new LostCard(card.Gpu) { By = StreamGpu.CardHung })
                {
                    decoder.Use(device.Gpu);
                    decoder.Prepare(time);
                    Assert.Equal((1, false, s_hevc), (hangs, decoder.OnProcessor, decoder.Hevc));
                    if (time is 2 or 3) Assert.True(decoder.Decode([1], PictureCodec.Hevc, true, picture, time));
                    if (time == 4) Assert.False(decoder.Decode([1], PictureCodec.H264, true, picture, time));
                    decoder.Dispose();
                }
            }
            Assert.Equal((2, true, s_hevc), (hangs, decoder.OnProcessor, decoder.Hevc));
            decoder.Use(card.Gpu);
            Assert.True(decoder.Decode([1], PictureCodec.H264, true, picture, 5));
        }

        /// <summary>The driver fails already when the decoder is
        /// opened.</summary>
        [Fact]
        public void ADecoderWhoseOpeningEndsTheDevice_IsLeftAtTheSecondTime()
        {
            using var card = new Card();
            LostCard device = null;
            using var decoder = new WatchDecoder(() => { }, (_, _, _) =>
            {
                device.Lost = true;
                throw new InvalidOperationException("CreateVideoDecoder 0x887A0005");
            }, _ => s_hevc);
            for (int time = 1; time <= 2; time++)
            {
                using (device = new LostCard(card.Gpu) { By = StreamGpu.DriverFailed })
                {
                    decoder.Use(device.Gpu);
                    decoder.Prepare(time);
                    decoder.Dispose();
                }
                Assert.Equal(time < 2 ? s_hevc : default, decoder.Hevc);
            }
        }

        /// <summary>The device ends while the card's decoder for H.264 opens, or
        /// while one that has just failed is let go. That is one trouble. The card
        /// keeps H.264, and the other PC is asked for a key frame. At the second time
        /// within a minute the processor takes over, whatever ended the device, because
        /// a decoder that never opens shows nothing.</summary>
        [Theory]
        [InlineData(0x887A0006, true)]  // DXGI_ERROR_DEVICE_HUNG
        [InlineData(0x887A0020, true)]  // DXGI_ERROR_DRIVER_INTERNAL_ERROR
        [InlineData(0x887A0005, true)]  // DXGI_ERROR_DEVICE_REMOVED
        [InlineData(0x887A0006, false)]
        public void ADecoderForH264ThatEndsTheDevice_IsLeftAtTheSecondTime(uint reason, bool opening)
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            LostCard device = null;
            int asked = 0;
            using var decoder = new WatchDecoder(() => asked++, (_, _, processor) =>
            {
                if (processor) return new MadeUpDecoder(_ => true);
                if (!opening) return new MadeUpDecoder(_ => throw new InvalidOperationException("ProcessOutput 0x80004005"), () => device.Lost = true);
                device.Lost = true;
                throw new InvalidOperationException("SetOutputType 0x887A0005");
            }, _ => default);
            void End(long now)
            {
                using (device = new LostCard(card.Gpu) { By = unchecked((int)reason) })
                {
                    decoder.Use(device.Gpu);
                    asked = 0;
                    decoder.Prepare(now);
                    Assert.False(decoder.Decode([1], PictureCodec.H264, true, picture, now));
                    Assert.Equal((true, 1), (device.Lost, asked));
                    decoder.Dispose(); // the player finds the device gone
                }
            }

            End(1);
            Assert.False(decoder.OnProcessor);
            End(WatchDecoder.TroubleLife + 2);
            Assert.False(decoder.OnProcessor);
            End(WatchDecoder.TroubleLife + 3);
            Assert.Equal((true, false), (decoder.OnProcessor, decoder.Failed));
            decoder.Use(card.Gpu);
            Assert.True(decoder.Decode([1], PictureCodec.H264, true, picture, WatchDecoder.TroubleLife + 4));
        }

        /// <summary>The decoder for HEVC hangs the card twice within a minute. The
        /// second time it fails first, and the driver ends the device while it is let
        /// go. HEVC is left for good then too, and not for the minute that follows a
        /// failure.</summary>
        [Fact]
        public void HevcThatFailsBeforeTheDeviceEnds_IsLeftAtTheSecondTimeToo()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            LostCard device = null;
            using var decoder = new WatchDecoder(() => { },
                (_, _, _) => new MadeUpDecoder(_ => throw new InvalidOperationException("DecoderBeginFrame 0x8000000A"), () => device.Lost = true), _ => s_hevc);
            for (int time = 1; time <= 2; time++)
            {
                using (device = new LostCard(card.Gpu) { By = StreamGpu.CardHung })
                {
                    decoder.Use(device.Gpu);
                    decoder.Prepare(time);
                    Assert.Equal(s_hevc, decoder.Hevc);
                    if (time == 2) Assert.False(decoder.Decode([1], PictureCodec.Hevc, true, picture, time));
                    decoder.Dispose();
                }
            }
            Assert.Equal(default, decoder.Hevc);
            decoder.Use(card.Gpu);
            decoder.Prepare(24 * 3600 * MediaClock.Second);
            Assert.Equal(default, decoder.Hevc);
        }

        // ─────────────────────────────────────────────
        //  The drawing
        // ─────────────────────────────────────────────

        /// <summary>A window that is never shown, for a swap chain.</summary>
        private sealed class Window : IDisposable
        {
            private const uint Popup = 0x80000000; // WS_POPUP, without WS_VISIBLE

            public readonly nint Handle = CreateWindowExW(0, "STATIC", null, Popup, 0, 0, 64, 64, 0, 0, 0, 0);

            public void Dispose() => DestroyWindow(Handle);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            private static extern nint CreateWindowExW(uint extended, string name, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint program, nint parameter);

            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool DestroyWindow(nint window);
        }

        /// <summary>How far two colors are apart in the channel that differs the
        /// most, of 255.</summary>
        internal static int Apart(uint one, uint other)
            => new[] { 0, 8, 16 }.Max(shift => Math.Abs((int)(one >> shift & 0xFF) - (int)(other >> shift & 0xFF)));

        /// <summary>The patch of the made-up screen that is farthest from its
        /// color, in a picture of any size.</summary>
        internal static int Worst(uint[] pixels, int across, (int X, int Y, int Width, int Height) at, int height)
            => Enumerable.Range(0, s_colors.Length).Max(n =>
            {
                int x = at.X + (n % 8 * 2 + 1) * at.Width / 16, y = at.Y + (n / 8 * 2 + 1) * (height - NumberRows) * at.Height / height / 8;
                return Apart(pixels[y * across + x], s_colors[n]);
            });

        /// <summary>Has the next picture of a watch show a screen, as if it had
        /// just been decoded.</summary>
        private static void Give(Card card, WatchCard watch, uint[] screen, int width, int height)
        {
            nint nv12 = card.Texture(width, height, format: StreamGpu.FormatNv12);
            card.Work.ToNv12(card.Texture(width, height, screen), nv12, width, height);
            watch.Coming.Fit(watch.Gpu, width, height, PictureColors.Bt709);
            card.Gpu.Copy(nv12, watch.Coming.Texture);
            watch.Keep();
        }

        /// <summary>What is in the window. The display has the picture itself, so
        /// it is drawn once more, as after a change of the window's
        /// size.</summary>
        private static uint[] Shown(Card card, WatchCard watch, int across, int down, bool fill = false)
        {
            watch.Draw(across, down, fill);
            return card.Read(watch.Back, across, down);
        }

        /// <summary>The window has the colors of the other PC's screen in any
        /// size, larger, smaller, and in another shape, with black beside the
        /// picture. No new picture has to come for that. The next one may have
        /// another size.</summary>
        [Fact]
        public void AtEverySizeOfTheWindow_ThePictureHasItsColors()
        {
            using var card = new Card();
            using var window = new Window();
            using var watch = new WatchCard(card.Gpu.Share(), window.Handle);
            Assert.False(watch.Shows);
            foreach (var (width, height) in new[] { (640, 360), (362, 642) })
            {
                Give(card, watch, Screen(width, height, 0xA5), width, height);
                watch.Show(width, height, false);
                Assert.True(watch.Shows);
                foreach (var (across, down) in new[] { (width, height), (1000, 500), (400, 700), (250, 140) })
                {
                    uint[] got = Shown(card, watch, across, down);
                    var at = watch.At;
                    Assert.InRange(Worst(got, across, at, height), 0, 3);
                    for (int i = 0; i < got.Length; i++)
                        if (i % across < at.X || i % across >= at.X + at.Width || i / across < at.Y || i / across >= at.Y + at.Height) Assert.Equal(0xFF000000, got[i]);
                }
            }
        }

        /// <summary>The user wants no black. The picture covers the window, in its
        /// colors, and the same is cut off on both sides.</summary>
        [Theory]
        [InlineData(400, 400)]
        [InlineData(700, 200)]
        public void WithoutBars_ThePictureCoversTheWindow(int across, int down)
        {
            const int Width = 640, Height = 360;
            using var card = new Card();
            using var window = new Window();
            using var watch = new WatchCard(card.Gpu.Share(), window.Handle);
            Give(card, watch, Enumerable.Range(0, Width * Height).Select(i => i % Width < Width / 2 ? 0xFFFF0000 : 0xFF0000FF).ToArray(), Width, Height);
            watch.Show(across, down, true);
            uint[] got = Shown(card, watch, across, down, true);
            for (int i = 0; i < got.Length; i++)
                if (Math.Abs(i % across - across / 2) > 3) Assert.InRange(Apart(got[i], i % across < across / 2 ? 0xFFFF0000 : 0xFF0000FF), 0, 3);
        }

        /// <summary>A picture is as large as it fits, or as large as the window
        /// needs, and in the middle. The other PC makes it for this window, with
        /// even sides, and a window with odd ones does not blur it.</summary>
        [Theory]
        [InlineData(1920, 1080, 1920, 1080, false, 0, 0, 1920, 1080)]
        [InlineData(1918, 1078, 1919, 1079, false, 0, 0, 1918, 1078)]
        [InlineData(1280, 720, 1920, 1200, false, 0, 60, 1920, 1080)]
        [InlineData(1080, 1920, 1920, 1080, false, 656, 0, 608, 1080)]
        [InlineData(256, 128, 100, 100, false, 0, 25, 100, 50)]
        [InlineData(1918, 1078, 1919, 1079, true, 0, 0, 1918, 1078)]
        [InlineData(1280, 720, 1920, 1200, true, -106, 0, 2133, 1200)]
        [InlineData(256, 128, 100, 100, true, -50, 0, 200, 100)]
        public void ThePlace_IsTheMiddle(int width, int height, int across, int down, bool fill, int x, int y, int right, int bottom)
            => Assert.Equal((x, y, right, bottom), WatchCard.Place(width, height, across, down, fill));

        /// <summary>NV12 has one color for each four pixels. Where red text ends
        /// on blue, the edge stays where it was on the other PC, and is as sharp
        /// as that allows.</summary>
        [Fact]
        public void TheEdgeOfAColor_StaysInItsPlace()
        {
            const int w = 256, h = 128, Edge = 100;
            const uint Red = 0xFFFF0000, Blue = 0xFF0000FF;
            using var card = new Card();
            using var window = new Window();
            using var watch = new WatchCard(card.Gpu.Share(), window.Handle);
            Give(card, watch, Enumerable.Range(0, w * h).Select(i => i % w < Edge ? Red : Blue).ToArray(), w, h);
            watch.Show(w, h, false);
            uint[] row = Shown(card, watch, w, h).Skip(h / 2 * w).Take(w).ToArray();
            for (int x = 0; x < w; x++)
                if (x is <= Edge - 2 or >= Edge + 2) Assert.InRange(Apart(row[x], x < Edge ? Red : Blue), 0, 3);
        }

        /// <summary>The same screen comes out the same, whichever way the other
        /// PC's encoder writes its colors, and with how many bits.</summary>
        [Theory]
        [InlineData(false, false, false)]
        [InlineData(false, true, false)]
        [InlineData(true, false, false)]
        [InlineData(true, true, false)]
        [InlineData(false, false, true)]
        [InlineData(true, true, true)]
        public void EveryWayToWriteColors_IsRead(bool bt601, bool whole, bool ten)
        {
            const int w = 256, h = 128;
            var colors = (bt601 ? PictureColors.Bt601 : PictureColors.Bt709) with { Whole = whole };
            using var card = new Card();
            using var window = new Window();
            using var watch = new WatchCard(card.Gpu.Share(), window.Handle);
            Write(card, watch, w, h, colors, ten, default, (x, y) =>
            {
                uint color = s_colors[y * 4 / h * 8 + x * 8 / w];
                return ((color >> 16) / 255.0, (color >> 8 & 0xFF) / 255.0, (color & 0xFF) / 255.0);
            });
            watch.Show(w, h, false);
            uint[] got = Shown(card, watch, w, h);
            for (int n = 0; n < s_colors.Length; n++) Assert.InRange(Apart(got[(n / 8 * 2 + 1) * h / 8 * w + (n % 8 * 2 + 1) * w / 16], s_colors[n]), 0, 3);
        }

        /// <summary>Has the next picture of a watch show colors from 0 to 1, in the
        /// numbers that an encoder writes for them (ITU-T H.265, E.3.1).</summary>
        private static void Write(Card card, WatchCard watch, int w, int h, PictureColors colors, bool ten, PictureLight light, Func<int, int, (double R, double G, double B)> color)
        {
            double step = ten ? 4 : 1, most = ten ? 1023 : 255;
            Fill(card, watch, w, h, colors, ten, light, (x, y, beside) =>
            {
                var (r, g, b) = color(x, y);
                double bright = colors.Red * r + (1 - colors.Red - colors.Blue) * g + colors.Blue * b;
                double value = beside == 0 ? (colors.Whole ? most * bright : step * (16 + 219 * bright))
                    : step * 128 + (colors.Whole ? most : step * 224) * (beside == 1 ? (b - bright) / (2 - 2 * colors.Blue) : (r - bright) / (2 - 2 * colors.Red));
                return (int)Math.Clamp(Math.Round(value), 0, most);
            });
        }

        /// <summary>Has the next picture of a watch be one of these numbers, as if it
        /// had just been decoded.</summary>
        /// <param name="number">Of a pixel, with 0 for its brightness, 1 for its blue
        /// and 2 for its red.</param>
        private static void Fill(Card card, WatchCard watch, int w, int h, PictureColors colors, bool ten, PictureLight light, Func<int, int, int, int> number)
        {
            const uint Staging = 3, ProcessorWrites = 0x10000;
            nint planes = card.Gpu.Texture(w, h, ten ? StreamGpu.FormatP010 : StreamGpu.FormatNv12, 0, usage: Staging, access: ProcessorWrites);
            Assert.Equal(0, card.Gpu.Map(planes, StreamGpu.MapWrite, 0, out var mapped));
            for (int y = 0; y < h * 3 / 2; y++)
                for (int x = 0; x < w; x++)
                {
                    int value = y < h ? number(x, y, 0) : number(x & ~1, (y - h) * 2, 1 + x % 2);
                    if (ten) MemoryMarshal.Cast<byte, ushort>(mapped.Row(y, w * 2))[x] = (ushort)(value << 6); // P010 has them in the upper bits
                    else mapped.Row(y, w)[x] = (byte)value;
                }
            card.Gpu.Unmap(planes);
            watch.Coming.Fit(watch.Gpu, w, h, colors, ten, light);
            card.Gpu.Copy(planes, watch.Coming.Texture);
            Marshal.Release(planes);
            watch.Keep();
        }

        // ─────────────────────────────────────────────
        //  HDR
        // ─────────────────────────────────────────────

        /// <summary>How an HDR stream writes its colors.</summary>
        private static readonly PictureColors s_hdr = PictureColors.Bt2020 with { Pq = true };

        /// <summary>The number from 0 to 1 that stands for a light in nits (SMPTE ST
        /// 2084).</summary>
        private static double Pq(double nits)
        {
            double p = Math.Pow(nits / 10000, 2610 / 16384.0);
            return Math.Pow((3424 / 4096.0 + 2413 / 128.0 * p) / (1 + 2392 / 128.0 * p), 2523 / 32.0);
        }

        /// <summary>Has the next picture of a watch be one in HDR, of patches beside
        /// one another.</summary>
        /// <param name="brightest">What the stream says of its light.</param>
        /// <param name="patches">The light in nits of BT.709's red, green and
        /// blue.</param>
        private static void GiveHdr(Card card, WatchCard watch, int w, int h, uint brightest, params (double R, double G, double B)[] patches)
            => Write(card, watch, w, h, s_hdr, true, new PictureLight { Brightest = brightest }, (x, _) =>
            {
                var (r, g, b) = patches[x * patches.Length / w];
                // The same color by BT.2020's red, green and blue (ITU-R BT.2087).
                return (Pq(0.6274 * r + 0.3293 * g + 0.0433 * b), Pq(0.0691 * r + 0.9195 * g + 0.0114 * b), Pq(0.0164 * r + 0.0880 * g + 0.8956 * b));
            });

        /// <summary>What is in the window in HDR: 10 bits of each color. Nothing but
        /// zeros comes from a swap chain that has another form.</summary>
        private static (int R, int G, int B)[] ShownHdr(Card card, WatchCard watch, int across, int down)
        {
            const uint Staging = 3, ProcessorReads = 0x20000, TenBits = 24; // DXGI_FORMAT_R10G10B10A2_UNORM
            watch.Draw(across, down, false);
            nint copy = card.Gpu.Texture(across, down, TenBits, 0, usage: Staging, access: ProcessorReads);
            card.Gpu.Copy(watch.Back, copy);
            Assert.Equal(0, card.Gpu.Map(copy, StreamGpu.MapRead, 0, out var mapped));
            var numbers = new (int, int, int)[across * down];
            for (int i = 0; i < numbers.Length; i++)
            {
                uint v = MemoryMarshal.Cast<byte, uint>(mapped.Row(i / across, across * 4))[i % across];
                numbers[i] = ((int)(v & 1023), (int)(v >> 10 & 1023), (int)(v >> 20 & 1023));
            }
            card.Gpu.Unmap(copy);
            Marshal.Release(copy);
            return numbers;
        }

        /// <summary>A display in HDR gets the numbers of the stream as they are, in
        /// full range. Any other one gets an ordinary color, in which 203 nits are
        /// white (ITU-R BT.2408) and the light above the curve's knee shares the room
        /// that is left (ITU-R BT.2390). The knee lies at 88 nits for pictures made for
        /// 1000, and at 40 for those made for 4000. The small picture for the window's
        /// background is always an ordinary one.</summary>
        /// <param name="number">The known one of that light in 10 bits and limited
        /// range.</param>
        [Theory]
        [InlineData(1000, 80, 490, 168)]
        [InlineData(1000, 203, 573, 229)]
        [InlineData(1000, 1000, 723, 255)]
        [InlineData(1000, 4000, 855, 255)]
        [InlineData(4000, 80, 490, 162)]
        [InlineData(4000, 203, 573, 208)]
        [InlineData(4000, 1000, 723, 250)]
        [InlineData(4000, 4000, 855, 255)]
        [InlineData(0, 203, 573, 229)] // a stream that says nothing of its light
        public void AKnownLight_IsRightOnEveryDisplay(uint brightest, double nits, int number, int ordinary)
        {
            const int w = 64, h = 32;
            Assert.Equal(number, (int)Math.Round(64 + 876 * Pq(nits)));
            using var card = new Card();
            using var window = new Window();
            using var watch = new WatchCard(card.Gpu.Share(), window.Handle) { Hdr = true };
            GiveHdr(card, watch, w, h, brightest, (nits, nits, nits));
            watch.Show(w, h, false);
            var (r, g, b) = ShownHdr(card, watch, w, h)[h / 2 * w + w / 2];
            foreach (int got in new[] { r, g, b }) Assert.InRange(got, (number - 64) * 1023 / 876.0 - 1, (number - 64) * 1023 / 876.0 + 1);
            uint gray = 0xFF000000 | (uint)ordinary * 0x010101;
            Assert.InRange(Apart(watch.Small(w).Pixels[h / 2 * w + w / 2], gray), 0, 1);

            watch.Hdr = false;
            Assert.InRange(Apart(Shown(card, watch, w, h)[h / 2 * w + w / 2], gray), 0, 1);
        }

        /// <summary>On an ordinary display a color of an HDR picture is the one it
        /// would be there, and a color that is too bright for it keeps its
        /// hue.</summary>
        [Fact]
        public void AnHdrColor_KeepsItsHueOnAnOrdinaryDisplay()
        {
            const int w = 512, h = 32;
            ((double R, double G, double B) Nits, uint Color)[] patches =
            [
                ((0, 0, 0), 0x000000), ((80, 40, 20), 0xA87B58), ((20, 80, 40), 0x58A87B), ((203, 30, 30), 0xE56060),
                ((30, 203, 30), 0x60E560), ((30, 30, 203), 0x6060E5), ((1000, 500, 250), 0xFFBC89), ((250, 250, 1000), 0x8989FF),
            ];
            using var card = new Card();
            using var window = new Window();
            using var watch = new WatchCard(card.Gpu.Share(), window.Handle);
            GiveHdr(card, watch, w, h, 1000, [.. patches.Select(p => p.Nits)]);
            watch.Show(w, h, false);
            uint[] got = Shown(card, watch, w, h);
            for (int n = 0; n < patches.Length; n++) Assert.InRange(Apart(got[h / 2 * w + (2 * n + 1) * w / (2 * patches.Length)], patches[n].Color), 0, 4);
        }

        /// <summary>The colors of an HDR picture sit at the left pixel of each pair,
        /// as in any other stream. A red that grows with each pixel comes out as it
        /// was. Colors that were looked for in the middle of the pair would be 1.7 of
        /// 1023 too low.</summary>
        [Fact]
        public void TheColorsOfAnHdrPicture_StayInTheirPlace()
        {
            const int w = 256, h = 64;
            using var card = new Card();
            using var window = new Window();
            using var watch = new WatchCard(card.Gpu.Share(), window.Handle) { Hdr = true };
            Fill(card, watch, w, h, s_hdr, true, default, (x, _, beside) => beside == 0 ? 500 : beside == 1 ? 512 : 256 + 2 * x);
            watch.Show(w, h, false);
            var row = ShownHdr(card, watch, w, h).Skip(h / 2 * w).Take(w - 1).ToArray(); // right of the last one there is no color any more
            for (int x = 0; x < row.Length; x++) Assert.InRange(row[x].R - 1023 * ((500 - 64) / 876.0 + 1.4746 * (256 + 2 * x - 512) / 896), -1, 1);
        }

        /// <summary>The other PC's display goes into HDR and leaves it, which it says
        /// with a key picture, at another size or the same one. The window here goes to
        /// a display in HDR and to one that is not. Each picture is in the window as it
        /// belongs there, the first one too, and the one that is there needs no new one
        /// for another display.</summary>
        [Fact]
        public void HdrThatComesAndGoes_ShowsEveryPictureRight()
        {
            const double White = 203;
            using var card = new Card();
            using var window = new Window();
            using var watch = new WatchCard(card.Gpu.Share(), window.Handle) { Hdr = true };
            void Ordinary(int w, int h, int number)
            {
                Give(card, watch, Screen(w, h, number), w, h);
                watch.Show(w, h, false);
                uint[] got = Shown(card, watch, w, h);
                Assert.InRange(Worst(got, w, watch.At, h), 0, 3);
                Assert.Equal((number, false, false), (NumberOf(got, w, h, h), watch.CameInHdr, watch.TakesHdr));
            }
            void AsItIs(int w, int h, double left)
            {
                var got = ShownHdr(card, watch, w, h);
                foreach (var (x, nits) in new[] { (w / 4, left), (w * 3 / 4, White) }) Assert.InRange(got[h / 2 * w + x].G, 1023 * Pq(nits) - 2, 1023 * Pq(nits) + 2);
                Assert.Equal((true, true), (watch.CameInHdr, watch.TakesHdr));
            }
            void Hdr(int w, int h, double left, uint brightest = 1000)
            {
                GiveHdr(card, watch, w, h, brightest, (left, left, left), (White, White, White));
                watch.Show(w, h, false);
                AsItIs(w, h, left);
            }
            Hdr(256, 128, 600);
            Ordinary(256, 128, 1);
            Ordinary(256, 128, 2);
            Hdr(256, 128, 500);
            Hdr(256, 128, 400, 4000);
            Hdr(320, 192, 300);
            Ordinary(256, 128, 3);
            Hdr(320, 192, 200);

            watch.Hdr = false;
            uint[] ordinary = Shown(card, watch, 320, 192);
            Assert.InRange(Apart(ordinary[96 * 320 + 240], 0xFFE5E5E5), 0, 1);
            Assert.Equal((true, false), (watch.CameInHdr, watch.TakesHdr));
            Ordinary(320, 192, 4);
            watch.Hdr = true;
            Ordinary(320, 192, 5);
            Hdr(320, 192, 100);
        }

        /// <summary>The last picture for a background: smaller, in its colors,
        /// and never larger than it was.</summary>
        [Fact]
        public void TheBackground_IsTheLastPicture()
        {
            using var card = new Card();
            using var window = new Window();
            using var watch = new WatchCard(card.Gpu.Share(), window.Handle);
            foreach (var (width, height, right, down) in new[] { (640, 360, 480, 270), (256, 128, 256, 128) })
            {
                Give(card, watch, Screen(width, height, 1), width, height);
                watch.Show(100, 100, false);
                var small = watch.Small(480);
                Assert.Equal((right, down), (small.Width, small.Height));
                Assert.InRange(Worst(small.Pixels, right, (0, 0, right, down), height), 0, 3);
            }
        }

        /// <summary>When the window goes to another graphics card's display, or
        /// the driver was updated, a second swap chain takes the window. Windows
        /// refuses it while anything is left of the first.</summary>
        [Fact]
        public void ANewCard_TakesTheWindowOver()
        {
            using var window = new Window();
            for (int turn = 1; turn <= 3; turn++)
            {
                using var gpu = Card.Renderer();
                using var watch = new WatchCard(gpu.Share(), window.Handle);
                foreach (var (across, down) in new[] { (300, 200), (200, 300) })
                {
                    watch.Coming.Fit(gpu, 256, 128, PictureColors.Bt709);
                    watch.Keep();
                    watch.Show(across, down, false);
                    Assert.True(watch.Shows);
                }
            }
        }

        /// <summary>The picture's thread hears when the card has finished, and
        /// does not wait for it.</summary>
        [Fact]
        public void TheCard_SaysWhenItIsDone()
        {
            using var card = new Card();
            using var window = new Window();
            using var watch = new WatchCard(card.Gpu.Share(), window.Handle);
            using var done = new ManualResetEvent(true);
            Give(card, watch, Screen(640, 360, 1), 640, 360);
            watch.Signal(done);
            Assert.True(done.WaitOne(TimeSpan.FromSeconds(20)));
        }

        // ─────────────────────────────────────────────
        //  When a picture is shown
        // ─────────────────────────────────────────────

        /// <summary>What a display shows of pictures that are ready at these
        /// times, in milliseconds. It takes what comes up to 0.65 ms before a
        /// refresh, and the program hears of the refresh 0.1 ms after
        /// it.</summary>
        /// <returns>How often a picture was shown for longer than its share, how
        /// many were left out, and how long each that was shown had to
        /// wait.</returns>
        private static (int Repeats, int LeftOut, double[] Waited) Display(double hertz, double[] ready)
        {
            const double Takes = 0.65, Late = 0.1;
            static long Time(double ms) => MediaClock.Second + (long)(ms * MediaClock.Millisecond);
            double period = 1000 / hertz;
            var pace = new WatchPace();
            var went = new Queue<(double At, int Picture)>();
            var waited = new List<double>();
            int waiting = 0, on = -1, repeats = 0;
            for (int next = 0, refresh = 1; next < ready.Length || pace.WantsRefresh || went.Count > 0;)
            {
                double at = refresh * period;
                if (next < ready.Length && ready[next] <= at + Late)
                {
                    if (pace.Ready(Time(ready[next]))) went.Enqueue((ready[next], next));
                    else waiting = next;
                    next++;
                    continue;
                }
                refresh++;
                int before = on;
                while (went.TryPeek(out var one) && one.At <= at - Takes)
                {
                    Assert.True(one.Picture > on);
                    on = went.Dequeue().Picture;
                }
                if (on != before) waited.Add(at - ready[on]);
                else if (on >= 0) repeats++;
                if (pace.WantsRefresh && pace.Refreshed(Time(at), Time(at + Late))) went.Enqueue((at + Late, waiting));
            }
            Assert.Equal(ready.Length - 1, on); // the last one is what a screen that has come to rest looks like
            return (repeats, ready.Length - waited.Count, [.. waited]);
        }

        private static double[] Times(double perSecond, double seconds, Func<double> late)
            => [.. Enumerable.Range(0, (int)(perSecond * seconds)).Select(i => 5 + i * 1000 / perSecond + late())];

        /// <summary>60 pictures a second on a 60 Hz display, and their clocks are
        /// not the same. One picture is left out, or shown twice, when a whole
        /// one has piled up or is missing, and none besides.</summary>
        [Theory]
        [InlineData(60.06, 1, 9, 11)]
        [InlineData(59.94, 11, 0, 0)]
        public void TwoClocks_CostOnePictureNowAndThen(double perSecond, int mostRepeats, int leastLeftOut, int mostLeftOut)
        {
            var random = new Random(1);
            foreach (double jitter in new[] { 0, 1.5 })
            {
                var (repeats, leftOut, _) = Display(60.0005, Times(perSecond, 167, () => jitter * random.NextDouble()));
                Assert.InRange(repeats, 0, mostRepeats);
                Assert.InRange(leftOut, leastLeftOut, mostLeftOut);
            }
        }

        /// <summary>Large pictures take the decoder longer, 26 ms where the usual
        /// one takes 19. With two clocks that are almost the same, that made one
        /// picture after another come late for ten minutes. Over 47 minutes it
        /// costs a few.</summary>
        [Theory]
        [InlineData(60.00036)]
        [InlineData(59.99964)]
        public void LargePictures_CostAFewInAnHour(double perSecond)
        {
            var random = new Random(5);
            double Decoding()
            {
                double normal = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
                return 16 + Math.Min(10, Math.Exp(1.16 + 0.40 * normal));
            }
            double[] ready = Times(perSecond, 47 * 60, Decoding);
            for (int i = 1; i < ready.Length; i++) ready[i] = Math.Max(ready[i], ready[i - 1] + 0.3); // one at a time
            var (repeats, leftOut, _) = Display(60, ready);
            Assert.InRange(repeats, 0, 6);
            Assert.InRange(leftOut, 0, 6);
        }

        /// <summary>The network stood still for 0.8 seconds, and 48 pictures come
        /// at once. The newest is on the display one refresh after the first of
        /// them. The delay is one refresh longer from then on, and for ten
        /// seconds.</summary>
        [Fact]
        public void APileBehindAGap_CostsOneRefresh()
        {
            const double Refresh = 1000 / 60.0;
            const int Gap = 600, Pile = 48;
            double[] ready = Times(60, 60, () => 0);
            for (int i = Gap; i < Gap + Pile; i++) ready[i] = ready[Gap + Pile] - 8 + (i - Gap) * 0.1;
            var (repeats, leftOut, waited) = Display(60, ready);
            Assert.InRange(repeats, Pile - 2, Pile + 1);
            Assert.InRange(leftOut, Pile - 1, Pile + 1);
            Assert.All(waited, w => Assert.InRange(w, 0, 2 * Refresh));
            Assert.All(waited.Take(Gap - 1), w => Assert.InRange(w, 0, Refresh));
            Assert.All(waited.Skip(Gap + WatchPace.Patience + 5), w => Assert.InRange(w, 0, Refresh));
        }

        /// <summary>A faster display shows every picture at its next refresh, and
        /// a slower one the newest at each of its own. The last one waits a
        /// refresh more when it is one that was to be left out for the next, and
        /// none comes.</summary>
        [Theory]
        [InlineData(60, 144, 0)]
        [InlineData(60, 75, 0)]
        [InlineData(24, 60, 0)]
        [InlineData(60, 30, 900)]
        [InlineData(120, 60, 1800)]
        public void EveryDisplay_GetsWhatItCanShow(double perSecond, double hertz, int leftOut)
        {
            var random = new Random(2);
            var (_, left, waited) = Display(hertz, Times(perSecond, 30, () => random.NextDouble()));
            Assert.InRange(left, leftOut * 0.98, leftOut * 1.02);
            Assert.InRange(waited[..^1].Max(), 0, 2000 / hertz);
            Assert.InRange(waited[^1], 0, 3000 / hertz);
        }

        /// <summary>Somebody picks more pictures a second than the display shows,
        /// because each one that shows is newer then. It goes at once, so what the
        /// display takes is the last one there was. One that waited for the next
        /// refresh would be a refresh older.</summary>
        [Theory]
        [InlineData(90, 60)]
        [InlineData(120, 60)]
        [InlineData(360, 60)]
        [InlineData(240, 144)]
        public void MorePicturesThanRefreshes_ShowTheNewest(double perSecond, double hertz)
        {
            const double Jitter = 1, Takes = 0.65;
            var random = new Random(3);
            var (repeats, _, waited) = Display(hertz, Times(perSecond, 30, () => Jitter * random.NextDouble()));
            Assert.Equal(0, repeats);
            // After the first second, and without the last picture, which no newer one follows.
            Assert.InRange(waited[(int)hertz..^1].Max(), 0, 1000 / perSecond + Jitter + Takes);
        }

        /// <summary>A display that the test turns.</summary>
        private sealed class MadeUpDisplay : IWatchDisplay
        {
            public readonly SemaphoreSlim Refreshes = new(0);
            public volatile int Waits;
            public volatile bool Gone;
            public bool Holds(nint window) => true;
            public bool Hdr => false;
            public long Card => 0;
            public StreamGpu Open() => null;
            public void WaitForRefresh() { Waits++; Refreshes.Wait(); }
            public void StayOn(bool on) { }
            public void Dispose() => Gone = true;
        }

        /// <summary>The display's refresh is waited for when a picture needs it,
        /// and never while the other PC's screen stands still. The display is
        /// given back when the last wait has ended.</summary>
        [Fact]
        public void ARefresh_IsWaitedForOnlyWhenAPictureNeedsIt()
        {
            var display = new MadeUpDisplay();
            int came = 0;
            var beat = new WatchBeat(display, () => Interlocked.Increment(ref came));
            void Until(Func<bool> done) => Assert.True(SpinWait.SpinUntil(done, TimeSpan.FromSeconds(20)));
            for (int i = 1; i <= 3; i++)
            {
                long before = MediaClock.Now;
                beat.Ask();
                Until(() => display.Waits == i);
                Assert.Equal(0, beat.Take());
                display.Refreshes.Release();
                Until(() => Volatile.Read(ref came) == i);
                Assert.InRange(beat.Take(), before, MediaClock.Now);
                Assert.Equal(0, beat.Take());
            }
            beat.Ask();
            Until(() => display.Waits == 4);
            beat.Dispose();
            Assert.False(display.Gone);
            display.Refreshes.Release();
            Until(() => display.Gone);
            Assert.Equal(4, display.Waits);
            beat.Dispose(); // the thread may be gone before the call that ended it returns
        }
    }
}
