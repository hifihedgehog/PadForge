using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;
using PadForge.Services.RemotePlay.Watch;
using Card = PadForge.Tests.RemotePlayPictureTests.Card;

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
        private static readonly uint[] s_colors =
        [
            0x000000, 0xFFFFFF, 0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0x00FFFF, 0xFF00FF,
            0x808080, 0x400000, 0x004000, 0x000040, 0xC08040, 0x40C080, 0x8040C0, 0xE0E0E0,
            0x202020, 0x7F3010, 0x10307F, 0x307F10, 0xF0C0A0, 0xA0F0C0, 0xC0A0F0, 0x506070,
            0x0A0A0A, 0xF5F5F5, 0x991122, 0x229911, 0x112299, 0xCCAA00, 0x00CCAA, 0xAA00CC,
        ];

        /// <summary>The patches, and under them the picture's number in white
        /// and black blocks.</summary>
        private const int NumberRows = 32, NumberBits = 8;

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
        private static List<byte[]> Stream(Card card, int width, int height, int pictures)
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

        // ─────────────────────────────────────────────
        //  The card, and then the processor
        // ─────────────────────────────────────────────

        /// <summary>Counts what is asked of it and does what the test
        /// says.</summary>
        private sealed class MadeUpDecoder(Func<byte, bool> decode) : IPictureDecoder
        {
            public bool Gone;
            public bool Decode(ReadOnlySpan<byte> bytes, WatchPicture into) => decode(bytes[0]);
            public void Dispose() => Gone = true;
        }

        /// <summary>A PC without a graphics driver, or with a card that has no
        /// decoder, shows the other PC all the same.</summary>
        [Fact]
        public void WithoutADecoderOnTheCard_TheProcessorDecodes()
        {
            using var card = new Card();
            using var decoder = new WatchDecoder(() => { });
            using var picture = new WatchPicture();
            decoder.Use(card.Gpu, 0);
            Assert.True(decoder.OnProcessor);
            int number = 0;
            foreach (byte[] sent in Stream(card, 640, 360, 4))
            {
                Assert.True(decoder.Decode(sent, number == 0, picture, 0));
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
            using var decoder = new WatchDecoder(() => asked++, (_, processor) =>
            {
                var made = new MadeUpDecoder(b => b != 0xFF || processor ? true : throw new InvalidOperationException("ProcessOutput 0x887A0005"));
                opened.Add((processor, made));
                return made;
            });
            decoder.Use(card.Gpu, 0);
            asked = 0;

            Assert.True(decoder.Decode([1], true, picture, 1));
            Assert.True(decoder.Decode([2], false, picture, 2));
            Assert.False(decoder.Decode([0xFF], false, picture, 3));
            Assert.Equal(1, asked);
            Assert.True(opened[0].Decoder.Gone);
            Assert.False(decoder.Decode([4], false, picture, 4));
            Assert.Single(opened);
            Assert.True(decoder.Decode([5], true, picture, 5));
            Assert.False(decoder.OnProcessor);

            Assert.False(decoder.Decode([0xFF], false, picture, 6));
            Assert.True(decoder.OnProcessor);
            Assert.True(decoder.Decode([7], true, picture, 7));
            Assert.True(decoder.Decode([0xFF], false, picture, 8));
            Assert.Equal([false, false, true], opened.Select(o => o.Processor));
            Assert.Equal(2, asked);
            Assert.False(decoder.Failed);
        }

        /// <summary>A card that fails once in a while, such as at a new driver,
        /// keeps its decoder.</summary>
        [Fact]
        public void ACardThatFailsOnceInAWhile_IsKept()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            using var decoder = new WatchDecoder(() => { }, (_, _) => new MadeUpDecoder(b => b != 0xFF ? true : throw new InvalidOperationException()));
            decoder.Use(card.Gpu, 0);
            for (long now = 1; now < 20 * WatchDecoder.TroubleLife; now += WatchDecoder.TroubleLife + 1)
            {
                Assert.True(decoder.Decode([1], true, picture, now));
                Assert.False(decoder.Decode([0xFF], false, picture, now));
            }
            Assert.False(decoder.OnProcessor);
        }

        /// <summary>When neither way works, the watch says so and tries no
        /// more. Nothing is asked of the other PC from then on.</summary>
        [Fact]
        public void WhenTheProcessorFailsToo_ItIsOver()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            int asked = 0, opened = 0;
            using var decoder = new WatchDecoder(() => asked++, (_, processor) =>
            {
                opened++;
                return processor ? new MadeUpDecoder(_ => throw new InvalidOperationException("ProcessInput")) : throw new InvalidOperationException("none");
            });
            decoder.Use(card.Gpu, 0);
            Assert.False(decoder.Decode([1], true, picture, 1));
            Assert.False(decoder.Failed);
            Assert.False(decoder.Decode([2], true, picture, 2));
            Assert.True(decoder.Failed);
            (asked, opened) = (0, 0);
            Assert.False(decoder.Decode([3], true, picture, 3));
            Assert.Equal((0, 0), (asked, opened));
        }

        /// <summary>A decoder that takes every picture and gives none back
        /// reports no error, and the user would look at a black window for
        /// good.</summary>
        [Fact]
        public void ADecoderThatStaysSilent_IsLeft()
        {
            using var card = new Card();
            using var picture = new WatchPicture();
            using var decoder = new WatchDecoder(() => { }, (_, processor) => new MadeUpDecoder(_ => processor));
            decoder.Use(card.Gpu, 0);
            int given = 0;
            while (!decoder.Decode([1], true, picture, 1)) Assert.InRange(++given, 1, 2 * (WatchDecoder.MostSilent + 1));
            Assert.True(decoder.OnProcessor);
        }
    }
}
