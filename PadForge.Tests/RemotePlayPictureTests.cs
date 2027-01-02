using System;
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
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Tests
{
    /// <summary>
    /// What Remote Play makes of a display's picture for each viewer: its size,
    /// its pace and its rate, the display a pick leads to, and the drawing. The
    /// drawing runs on Windows' own software renderer, so it comes out the same
    /// on every PC. Nothing here reads a display or opens an encoder.
    /// </summary>
    public class RemotePlayPictureTests
    {
        private const long Second = MediaClock.Second, Millisecond = MediaClock.Millisecond;

        // ─────────────────────────────────────────────
        //  Size
        // ─────────────────────────────────────────────

        /// <summary>A page may send any numbers. What comes of them is a screen
        /// that could exist, held sideways.</summary>
        [Theory]
        [InlineData(2532, 1170, 60, 2532, 1170, 60)]
        [InlineData(1170, 2532, 60, 2532, 1170, 60)]
        [InlineData(0, 0, 0, 256, 128, 60)]
        [InlineData(1, 1, 1, 256, 128, 30)]
        [InlineData(2560, 1440, 165, 2560, 1440, 165)]
        [InlineData(-5, int.MaxValue, 1000, 7680, 128, 240)]
        public void AWish_IsAScreenThatCouldExist(int width, int height, int fps, int longer, int shorter, int most)
            => Assert.Equal(new StreamWish(RemotePlayQuality.Best, longer, shorter, most, 2.5f),
                StreamWish.Of(new RemotePlayView { Quality = RemotePlayQuality.Best, Pointer = 2.5 }, new LinkStreamWish(0, width, height, fps), true));

        /// <summary>HEVC counts while it is the viewer's favorite and the
        /// connection has a number for it. H.264 is there for a viewer that names
        /// it, and for one that names nothing.</summary>
        [Fact]
        public void AWish_KnowsWhatTheViewerDecodes()
        {
            LinkCodec hevc = new(PictureCodec.Hevc, 4096, 2176) { AsIs = true }, h264 = new(PictureCodec.H264, 1920, 1088), any = default(LinkStreamWish).Codecs[0];
            static (LinkCodec? Hevc, LinkCodec? H264) Of(bool carried, params LinkCodec[] codecs)
            {
                var wish = StreamWish.Of(new RemotePlayView(), new LinkStreamWish(0, 1920, 1080, 60) { Codecs = codecs }, carried);
                return (wish.Hevc, wish.H264);
            }
            Assert.Equal((hevc, h264), Of(true, hevc, h264));
            Assert.Equal((null, h264), Of(false, hevc, h264));
            Assert.Equal((null, h264), Of(true, h264, hevc));
            Assert.Equal((hevc, null), Of(true, hevc));
            Assert.Equal((null, any), Of(true));
        }

        /// <summary>What was picked by hand counts in place of the viewer's screen,
        /// and what was left open is as in the best quality. While Custom is off its
        /// values mean nothing.</summary>
        [Fact]
        public void WhatWasPickedByHand_CountsInPlaceOfTheScreen()
        {
            var phone = new LinkStreamWish(0, 2532, 1170, 60);
            var view = new RemotePlayView { Quality = RemotePlayQuality.Balanced, Custom = true };
            var best = StreamWish.Of(new RemotePlayView { Quality = RemotePlayQuality.Best }, phone, true);
            Assert.Equal(best, StreamWish.Of(view, phone, true));
            (view.Lines, view.Frames, view.Kbit) = (2160, 480, 400_000);
            Assert.Equal(new StreamWish(RemotePlayQuality.Best, int.MaxValue, 2160, 480, 1) { Picked = (2160, 480, 400_000_000) }, StreamWish.Of(view, phone, true));
            (view.Lines, view.Frames, view.Kbit) = (0, 10, 0);
            Assert.Equal(best with { Fps = 10, Picked = (0, 10, 0) }, StreamWish.Of(view, phone, true));
            view.Custom = false;
            Assert.Equal(best with { Quality = RemotePlayQuality.Balanced }, StreamWish.Of(view, phone, true));
        }

        /// <summary>A codec that was picked by hand takes the place of the viewer's
        /// favorite where it decodes that one at all.</summary>
        [Fact]
        public void ACodecPickedByHand_CountsWhereTheViewerDecodesIt()
        {
            LinkCodec hevc = new(PictureCodec.Hevc, 4096, 2176), h264 = new(PictureCodec.H264, 1920, 1088);
            static (LinkCodec? Hevc, LinkCodec? H264) Of(RemotePlayCodec pick, bool custom, params LinkCodec[] codecs)
            {
                var wish = StreamWish.Of(new RemotePlayView { Custom = custom, Codec = pick }, new LinkStreamWish(0, 1920, 1080, 60) { Codecs = codecs }, true);
                return (wish.Hevc, wish.H264);
            }
            Assert.Equal((null, h264), Of(RemotePlayCodec.H264, true, hevc, h264));
            Assert.Equal((hevc, null), Of(RemotePlayCodec.H264, true, hevc));
            Assert.Equal((hevc, h264), Of(RemotePlayCodec.Hevc, true, h264, hevc));
            Assert.Equal((null, h264), Of(RemotePlayCodec.Hevc, true, h264));
            Assert.Equal((null, h264), Of(RemotePlayCodec.Automatic, true, h264, hevc));
            Assert.Equal((hevc, h264), Of(RemotePlayCodec.H264, false, hevc, h264));
        }

        /// <summary>The lines that were picked are the picture's shorter side. They go
        /// beyond the viewer's screen and never beyond the display or the viewer's
        /// decoder.</summary>
        [Theory]
        [InlineData(2560, 1600, 1200, 8192, 4320, 1920, 1200)]
        [InlineData(1600, 2560, 1200, 8192, 4320, 1200, 1920)]
        [InlineData(7680, 4320, 4320, 8192, 4320, 7680, 4320)]
        [InlineData(7680, 4320, 4320, 4096, 2304, 4096, 2304)]
        [InlineData(1920, 1080, 4320, 8192, 4320, 1920, 1080)]
        [InlineData(5120, 1440, 720, 8192, 4320, 2560, 720)]
        [InlineData(1920, 1080, 240, 8192, 4320, 426, 240)]
        public void PickedLines_AreTheShorterSide(int width, int height, int lines, int across, int down, int right, int bottom)
        {
            var wish = StreamWish.Of(new RemotePlayView { Custom = true, Lines = lines }, new LinkStreamWish(0, 640, 360, 60), true);
            Assert.Equal((right, bottom), PictureSize.Fit(width, height, wish, int.MaxValue, new LinkCodec(PictureCodec.Hevc, across, down)));
        }

        /// <summary>The picture has the display's shape and as many lines as
        /// the quality and the viewer's screen allow. It is never larger than
        /// the display, and its sides are even.</summary>
        [Theory]
        [InlineData(2560, 1600, 2532, 1170, 1080, 1728, 1080)]
        [InlineData(2560, 1600, 2532, 1170, 720, 1152, 720)]
        [InlineData(2560, 1600, 2532, 1170, int.MaxValue, 1872, 1170)]
        [InlineData(1920, 1080, 2532, 1170, int.MaxValue, 1920, 1080)]
        [InlineData(1080, 1920, 2532, 1170, 1080, 1080, 1920)]
        [InlineData(3440, 1440, 2532, 1170, int.MaxValue, 2532, 1058)]
        [InlineData(1366, 768, 2532, 1170, 720, 1280, 720)]
        [InlineData(7680, 4320, 7680, 4320, int.MaxValue, 4096, 2304)]
        [InlineData(5120, 1440, 256, 128, 1080, 256, 128)]
        public void ThePicture_FitsTheViewersScreen(int width, int height, int longer, int shorter, int lines, int right, int down)
            => Assert.Equal((right, down), PictureSize.Fit(width, height, new StreamWish(RemotePlayQuality.Best, longer, shorter, 60, 1), lines, default(LinkStreamWish).Codecs[0]));

        /// <summary>Nor is it larger than what the viewer decodes, whichever way
        /// round the display and the viewer's numbers are. HEVC goes as far as
        /// the viewer does, and has 144 lines at least.</summary>
        [Theory]
        [InlineData(PictureCodec.Hevc, 8192, 4352, 7680, 4320, 7680, 4320)]
        [InlineData(PictureCodec.Hevc, 4096, 2176, 2160, 3840, 2160, 3840)]
        [InlineData(PictureCodec.Hevc, 1920, 1088, 2560, 1600, 1740, 1088)]
        [InlineData(PictureCodec.H264, 1088, 1920, 2560, 1600, 1740, 1088)]
        [InlineData(PictureCodec.H264, 8192, 4352, 7680, 4320, 4096, 2304)]
        [InlineData(PictureCodec.Hevc, 1, 1, 5120, 1440, 256, 144)]
        [InlineData(PictureCodec.H264, 1, 1, 5120, 1440, 256, 128)]
        public void ThePicture_FitsTheViewersDecoder(PictureCodec codec, int longest, int shortest, int width, int height, int right, int down)
            => Assert.Equal((right, down), PictureSize.Fit(width, height, new StreamWish(RemotePlayQuality.Best, 7680, 4320, 60, 1), int.MaxValue, new LinkCodec(codec, longest, shortest)));

        /// <summary>A decoder may take its largest picture as it is and not turned. A
        /// wide display keeps its full size on it, and the picture of one that stands
        /// upright is no higher than that.</summary>
        [Theory]
        [InlineData(PictureCodec.Hevc, 4096, 2304, 2560, 1440, 2560, 1440)]
        [InlineData(PictureCodec.Hevc, 4096, 2304, 7680, 4320, 4096, 2304)]
        [InlineData(PictureCodec.Hevc, 4096, 2304, 1080, 1920, 1080, 1920)]
        [InlineData(PictureCodec.Hevc, 4096, 2304, 1440, 2560, 1296, 2304)]
        [InlineData(PictureCodec.Hevc, 2560, 1440, 1440, 2560, 810, 1440)]
        [InlineData(PictureCodec.Hevc, 1080, 1920, 1080, 1920, 1080, 1920)]
        [InlineData(PictureCodec.Hevc, 1080, 1920, 1920, 1080, 1080, 606)]
        [InlineData(PictureCodec.H264, 8192, 8192, 4320, 7680, 2304, 4096)]
        public void ADecoderThatTurnsNothing_GetsWhatItTakes(PictureCodec codec, int across, int down, int width, int height, int right, int bottom)
            => Assert.Equal((right, bottom), PictureSize.Fit(width, height, new StreamWish(RemotePlayQuality.Best, 7680, 4320, 60, 1), int.MaxValue, new LinkCodec(codec, across, down) { AsIs = true }));

        /// <summary>AMD's newest encoders take HEVC from 384 pixels across on. A
        /// display that stands upright, or is square, gets that in a small window
        /// and on a thin line too. A display that is narrower keeps its size, and
        /// H.264 has no such limit.</summary>
        [Theory]
        [InlineData(PictureCodec.Hevc, 1080, 1920, 640, 360, 1080, 384, 682)]
        [InlineData(PictureCodec.Hevc, 1080, 1920, 2532, 1170, 360, 384, 682)]
        [InlineData(PictureCodec.Hevc, 1080, 1920, 2532, 1170, 540, 540, 960)]
        [InlineData(PictureCodec.Hevc, 1920, 1920, 2532, 1170, 360, 384, 384)]
        [InlineData(PictureCodec.Hevc, 1920, 1080, 2532, 1170, 360, 640, 360)]
        [InlineData(PictureCodec.Hevc, 320, 1480, 2532, 1170, 180, 320, 1480)]
        [InlineData(PictureCodec.H264, 1080, 1920, 640, 360, 1080, 360, 640)]
        [InlineData(PictureCodec.H264, 1080, 1920, 2532, 1170, 360, 360, 640)]
        public void AnUprightPictureInHevc_IsWideEnoughForEveryEncoder(PictureCodec codec, int width, int height, int longer, int shorter, int lines, int right, int down)
            => Assert.Equal((right, down), PictureSize.Fit(width, height, new StreamWish(RemotePlayQuality.Best, longer, shorter, 60, 1), lines, new LinkCodec(codec, 8192, 4352)));

        /// <summary>For a card whose HEVC encoder refused the picture of a large
        /// display, it is no larger than HEVC's levels 5 to 5.2 allow. Every
        /// encoder takes that. The picture of a smaller display stays as it
        /// is.</summary>
        [Theory]
        [InlineData(5120, 2880, 3868, 2176)]
        [InlineData(2880, 5120, 2176, 3868)]
        [InlineData(5120, 1440, 4096, 1152)]
        [InlineData(3840, 2400, 3480, 2176)]
        [InlineData(3840, 2160, 3840, 2160)]
        public void ThePictureForAnOlderCard_IsNoLargerThanLevel5(int width, int height, int right, int down)
        {
            static EncoderPlan Plan(int w, int h) => new(w, h, 60, 50_000_000, "640c", PictureCodec.Hevc);
            var codec = PictureSize.Sure(new LinkCodec(PictureCodec.Hevc, 8192, 4352));
            Assert.Equal((right, down), PictureSize.Fit(width, height, new StreamWish(RemotePlayQuality.Best, 7680, 4320, 60, 1), int.MaxValue, codec));
            Assert.False(PictureSize.MayBeRefused(Plan(right, down)));
            Assert.Equal((right, down) != (width, height), PictureSize.MayBeRefused(Plan(width, height)));
        }

        /// <summary>For such a card the size of a decoder that turns nothing is cut as
        /// well, and it is not turned.</summary>
        [Theory]
        [InlineData(8192, 4352, 4096, 2176)]
        [InlineData(4096, 2304, 4096, 2176)]
        [InlineData(1088, 1920, 1088, 1920)]
        public void ForAnOlderCard_ADecodersSizeIsCutAndNotTurned(int width, int height, int across, int down)
            => Assert.Equal(new LinkCodec(PictureCodec.Hevc, across, down) { AsIs = true }, PictureSize.Sure(new LinkCodec(PictureCodec.Hevc, width, height) { AsIs = true }));

        /// <summary>A quality's rate is for the largest pictures it gives.
        /// Smaller ones get fewer bits, which a slow device has to take as
        /// well.</summary>
        [Theory]
        [InlineData(RemotePlayQuality.Balanced, 1728, 1080, 60, 20_000_000)]
        [InlineData(RemotePlayQuality.Balanced, 1152, 720, 60, 9_953_280)]
        [InlineData(RemotePlayQuality.Balanced, 864, 540, 60, 5_598_720)]
        [InlineData(RemotePlayQuality.Balanced, 256, 128, 30, 1_000_000)]
        [InlineData(RemotePlayQuality.Fastest, 1280, 720, 60, 10_000_000)]
        [InlineData(RemotePlayQuality.Best, 2560, 1600, 60, 50_000_000)]
        [InlineData(RemotePlayQuality.Best, 1152, 720, 60, 19_906_560)]
        public void SmallPictures_GetFewerBits(RemotePlayQuality quality, int width, int height, int fps, int rate)
            => Assert.Equal(rate, QualityLimits.Of(quality).RateOf((width, height), fps));

        /// <summary>Pictures in 4K at 60 a second have as many pixels as those of
        /// 1080 lines at 240, and both get 80 Mbit/s in the best quality. Up to
        /// 1440 lines at 60 it stays at 50. Eight times the pixels a second get four
        /// times the bits.</summary>
        [Theory]
        [InlineData(RemotePlayQuality.Best, 1280, 720, 165, 50_000_000)]
        [InlineData(RemotePlayQuality.Best, 2560, 1440, 60, 50_000_000)]
        [InlineData(RemotePlayQuality.Best, 1920, 1080, 144, 56_910_293)]
        [InlineData(RemotePlayQuality.Best, 3840, 2160, 30, 50_396_842)]
        [InlineData(RemotePlayQuality.Best, 2560, 1440, 120, 73_958_536)]
        [InlineData(RemotePlayQuality.Best, 3840, 2160, 60, 80_000_000)]
        [InlineData(RemotePlayQuality.Best, 1920, 1080, 240, 80_000_000)]
        [InlineData(RemotePlayQuality.Best, 2560, 1440, 240, 117_401_858)]
        [InlineData(RemotePlayQuality.Best, 7680, 4320, 60, 201_587_368)]
        [InlineData(RemotePlayQuality.Best, 7680, 4320, 120, 320_000_000)]
        [InlineData(RemotePlayQuality.Fastest, 1280, 720, 120, 10_079_368)]
        [InlineData(RemotePlayQuality.Fastest, 1280, 720, 165, 12_463_359)]
        [InlineData(RemotePlayQuality.Fastest, 1280, 720, 240, 16_000_000)]
        [InlineData(RemotePlayQuality.Balanced, 2560, 1080, 60, 20_000_000)]
        public void ManyPixelsASecond_GetMoreBits(RemotePlayQuality quality, int width, int height, int fps, int rate)
            => Assert.Equal(rate, QualityLimits.Of(quality).RateOf((width, height), fps));

        // ─────────────────────────────────────────────
        //  Pace and rate
        // ─────────────────────────────────────────────

        /// <summary>A viewer that asked for 60 pictures a second gets no more of
        /// a display that changes 240 times, and every one of a display at 60.02
        /// or of a film. One that asked for 240 gets every one of such a
        /// display.</summary>
        [Theory]
        [InlineData(60, 240, 122, 125)]
        [InlineData(60, 60.02, 120, 121)]
        [InlineData(60, 24, 48, 48)]
        [InlineData(240, 239.96, 478, 480)]
        [InlineData(240, 480, 480, 497)]
        public void ThePace_IsWhatTheViewerAskedFor(int fps, double changes, int least, int most)
        {
            var pace = new PicturePace();
            int pictures = 0;
            for (long at = 0; at < 2 * Second; at += Millisecond / 10)
            {
                long change = (long)(at * changes / Second), now = Second + at;
                if (now >= pace.Need(change, false)) pace.Went(++pictures, change, pictures == 1, fps, 1920 * 1080, now);
            }
            Assert.InRange(pictures, least, most);
        }

        /// <summary>Windows says 29 of a display at 29.97 Hz and 23 of one at
        /// 23.976. A viewer still gets every picture of it as soon as it is
        /// drawn.</summary>
        [Theory]
        [InlineData(23.976)]
        [InlineData(29.97)]
        [InlineData(59.94)]
        [InlineData(143.86)]
        public void ADisplayWhoseRateWindowsCuts_HoldsNoPictureBack(double draws)
        {
            const int Minute = 60;
            var pace = new PicturePace();
            int fps = RemotePlayDisplay.Whole((int)draws);
            long At(int change) => Second + (long)(change * Second / draws);
            long latest = 0;
            for (int change = 1; change < Minute * draws; change++)
            {
                long now = Math.Max(At(change), pace.Need(change, false));
                latest = Math.Max(latest, now - At(change));
                pace.Went(change, change, false, fps, FullHd, now);
            }
            Assert.Equal(0, latest);
        }

        /// <summary>Windows.Graphics.Capture waits a quarter of a picture's time
        /// between two of them, four milliseconds at most, and one at least, since
        /// Windows heeds nothing shorter.</summary>
        [Theory]
        [InlineData(0, 4)]
        [InlineData(30, 4)]
        [InlineData(60, 4)]
        [InlineData(120, 2.0833)]
        [InlineData(240, 1.0417)]
        [InlineData(360, 1)]
        public void TheSecondCapture_WaitsAQuarterOfAPicture(int fps, double millis)
            => Assert.Equal(millis, DisplayGraphicsCapture.Interval(fps).TotalMilliseconds, 3);

        private const int FullHd = 1920 * 1080;

        /// <summary>A screen that shows one picture and then stands still, on a
        /// line that carries so many bits a second.</summary>
        /// <param name="bits">What the encoder sends, by the picture's share and by
        /// what it has sent before.</param>
        /// <returns>The repeats, the bits of them all, and when the last one
        /// went, in seconds after the picture.</returns>
        private static (int Repeats, double Bits, double Last) Settle(PicturePace pace, double rate, Func<double, double, double> bits)
        {
            pace.Went(1, 1, true, 60, FullHd, Second);
            int repeats = 0;
            double sent = 0;
            long last = Second;
            for (long now = Second; now < 60 * Second; now += Millisecond)
            {
                if (now < pace.Need(1, false)) continue;
                double share = rate * (now - last) / Second, came = bits(share, sent);
                pace.Went(++repeats + 1, 1, false, 60, FullHd, now);
                pace.CameOut(repeats + 1, came, share);
                (sent, last) = (sent + came, now);
            }
            Assert.Equal(long.MaxValue, pace.Need(1, false));
            return (repeats, sent, (last - Second) / (double)Second);
        }

        /// <summary>When a screen comes to rest, the same picture goes out again
        /// until the encoder has nothing left to add, for two seconds at most.
        /// Nothing is sent after that, and a viewer that lost something still
        /// gets a whole picture at once.</summary>
        [Fact]
        public void AStillScreen_SettlesAndRests()
        {
            const double Rate = 20e6, Empty = 1000;
            var pace = new PicturePace();
            Assert.Equal(3, Settle(pace, Rate, (_, _) => Empty).Repeats);
            Assert.InRange(pace.Need(1, true), 0, 60 * Second);
            Assert.InRange(pace.Need(2, false), 0, 60 * Second);
            Assert.InRange(Settle(new PicturePace(), Rate, (share, sent) => sent < 2e6 ? share : Empty).Last, 0.2, 0.5);
            Assert.InRange(Settle(new PicturePace(), Rate, (share, _) => share).Last, 2, 2.2);
        }

        /// <summary>On a thin line the bits that make a page of text sharp take many
        /// seconds, and the repeats go on for as long. An encoder may also send them
        /// in lumps and next to nothing in between, until a lump is made up for, or
        /// have a few small pictures in a row by chance. That is no end.</summary>
        [Theory]
        [InlineData(150_000, "even")]
        [InlineData(150_000, "lumps")]
        [InlineData(600_000, "even")]
        [InlineData(600_000, "lumps")]
        [InlineData(600_000, "chance")]
        public void AStillScreen_GetsSharpOnAThinLineToo(double rate, string encoder)
        {
            const double Enough = 3.5e6, Empty = 1500;
            double saves = 0, uses = encoder == "chance" ? 0.55 : 1;
            var random = new Random(1);
            var (_, bits, last) = Settle(new PicturePace(), rate, (share, sent) =>
            {
                double came = sent >= Enough || saves < 0 ? Empty
                    : encoder == "lumps" ? 160_000 : encoder == "chance" ? (0.1 + 0.9 * random.NextDouble()) * share : share;
                if (encoder == "lumps") saves += share - came;
                return came;
            });
            Assert.InRange(bits, Enough, Enough * 1.06);
            Assert.InRange(last, Enough / rate / uses * 0.9, Enough / rate / uses + 3);
            // One that always finds something more ends all the same.
            Assert.InRange(Settle(new PicturePace(), rate, (share, _) => share).Last, Math.Min(10, PicturePace.LongestSettling / Second - 1), PicturePace.LongestSettling / Second + 1);
        }

        /// <summary>An encoder that sends half as much again as it was asked for
        /// is asked for less, until what comes out is what the network carries.
        /// A picture after a pause gets what the network carries in a
        /// thirtieth of a second at most, so a game at 30 pictures a second has
        /// the whole rate, whatever the viewer asked for.</summary>
        [Fact]
        public void TheRate_IsWhatComesOut()
        {
            const int Target = 10_000_000, Fps = 60;
            var rate = new PictureRate();
            Assert.Equal((Target, Target * 2), (rate.Ask(Target, Fps, 0), rate.Ask(Target, Fps, 10 * Second)));
            Assert.InRange(rate.Ask(Target, Fps, Second / 40), Target * 1.49, Target * 1.51);
            foreach (int most in new[] { 30, 60, 90, 120 })
            {
                Assert.InRange(rate.Ask(Target, most, Second / 30) * 30.0 / most, Target * 0.99, Target * 1.01);
                Assert.Equal(Target * Math.Max(2, most / 30), rate.Ask(Target, most, 10 * Second));
            }
            long now = Second;
            for (int i = 0; i < 10 * Fps; i++, now += Second / Fps)
            {
                int asked = rate.Ask(Target, Fps, Second / Fps);
                rate.CameOut((int)(asked * 1.5 / Fps), asked / (double)Fps, now);
            }
            Assert.InRange(rate.Over, 1.49, 1.51);
            Assert.InRange(rate.Lately(now), Target * 0.97, Target * 1.03);
            Assert.InRange(rate.Lately(now + 5 * Second), 0, Target * 0.01);
            Assert.InRange(rate.Often(now), Fps * 0.97, Fps * 1.03);
            Assert.InRange(rate.Often(now + 5 * Second), 0, Fps * 0.01);
        }

        /// <summary>The card's encoder has room for the largest picture it may
        /// be asked for, and for nothing larger. That one would only stand on
        /// the network for longer.</summary>
        [Theory]
        [InlineData(30)]
        [InlineData(60)]
        [InlineData(90)]
        [InlineData(120)]
        [InlineData(240)]
        public void TheEncodersBuffer_HoldsTheLargestPicture(int fps)
        {
            var plan = new EncoderPlan(1920, 1080, fps, 50_000_000, "640c");
            double largest = new PictureRate().Ask(plan.MostRate, fps, 10 * Second) / 8.0 / fps;
            Assert.InRange(HardwareEncoder.Buffer(plan), largest - 1, largest + 1);
        }

        /// <summary>A browser shows no picture that has more packets than it has
        /// places. So there is no room for one in the encoder either.</summary>
        [Fact]
        public void TheEncodersBuffer_HoldsNoMoreThanTheViewerDoes()
        {
            var plan = new EncoderPlan(7680, 4320, 60, 800_000_000, "640c", PictureCodec.Hevc);
            Assert.InRange(HardwareEncoder.Buffer(plan), 3_333_000u, 3_334_000u);
            Assert.Equal(1_800_000u, HardwareEncoder.Buffer(plan with { MostPicture = 1_800_000 }));
            Assert.Equal(HardwareEncoder.Buffer(plan), HardwareEncoder.Buffer(plan with { MostPicture = 4_000_000 }));
        }

        /// <summary>Who picks many lines and few bits gets fewer pictures a second
        /// than thirty, and each has more bits. The encoder has room for one of
        /// those. With less room NVIDIA's sends far more than it was asked
        /// for.</summary>
        [Theory]
        [InlineData(PictureCodec.Hevc, 200_000)]
        [InlineData(PictureCodec.Hevc, 1_000_000)]
        [InlineData(PictureCodec.H264, 1_000_000)]
        [InlineData(PictureCodec.H264, 10_000_000)]
        public void TheEncodersBuffer_HoldsOnePictureOfAThinLine(PictureCodec codec, int rate)
        {
            var lines = new PictureLines { PickedLines = true };
            lines.Guess(1080, _ => PictureLines.Least((1920, 1080), 1, codec), rate, 60, 0);
            double one = rate / 8.0 / Math.Min(lines.Often(60), 30);
            Assert.InRange(HardwareEncoder.Buffer(new EncoderPlan(1920, 1080, 60, rate, "640c", codec)), one - 1, one + 1);
        }

        /// <summary>Motion on a slow network gets fewer lines, the sooner the more
        /// is missing, and a screen that comes to rest has all of them again after
        /// five seconds. A faster network brings back as many at once as it has
        /// enough for, after five seconds or, with plenty, after half of them. One
        /// that carries next to nothing takes two steps down at once. An encoder that
        /// cannot send as little as the network carries gets fewer lines too.</summary>
        [Fact]
        public void TheLines_FollowTheNetwork()
        {
            const int Full = 1080;
            var lines = new PictureLines();
            long now = Second;
            int After(double seconds, double rate, bool moves = true, double over = 1)
            {
                for (long end = now + (long)(seconds * Second); now < end; now += 100 * Millisecond)
                    lines.Look(Full, l => PictureLines.Least((l * 16 / 9, l), 1, PictureCodec.H264), rate, moves ? rate : rate / 10, over, 60, now, costs: over > 1 ? over * rate / 60 : 0);
                return Math.Min(lines.Most, Full);
            }
            Assert.Equal(1080, After(10, 8e6));
            Assert.Equal(1080, After(1.3, 2e6));                                      // a third of what 1080 lines need
            Assert.Equal(720, After(0.5, 2e6));
            Assert.Equal(720, After(10, 2e6));                                        // four fifths of what 720 need
            Assert.Equal(540, After(10, 2e6));
            Assert.Equal(540, After(4, 2e6, moves: false));
            Assert.Equal(1080, After(2, 2e6, moves: false));

            Assert.Equal(540, After(20, 2e6));
            Assert.Equal(540, After(3.2, 4e6));                                       // 1.6 times what 720 lines need
            Assert.Equal(720, After(0.5, 4e6));
            Assert.Equal(720, After(3.5, 8e6));
            Assert.Equal(1080, After(1, 8e6));

            Assert.Equal(1080, After(0.5, 0.3e6));
            Assert.Equal(540, After(0.5, 0.3e6));
            Assert.Equal(360, After(1, 0.3e6));
            Assert.Equal(360, After(2, 8e6));
            Assert.Equal(1080, After(1, 8e6));

            Assert.Equal(720, After(1.5, 8e6, over: 1.3));
        }

        /// <summary>A size begins with a key picture, which takes eight times as much
        /// as the ones behind it. So the encoder is asked for half for some seconds
        /// and sends more than that. What counts is what the pictures behind it take.
        /// Where the line has 29 kbit for each, a game that takes 24 keeps its size
        /// for a minute, and one that takes more loses it within two seconds. The
        /// next one is 540 lines, of which the line carries twice as many, and no
        /// smaller one.</summary>
        [Theory]
        [InlineData(24, 60, 60, 720)]
        [InlineData(30, 1.9, 2.1, 540)]
        [InlineData(40, 1.6, 1.8, 540)]
        [InlineData(60, 1.3, 1.5, 540)]
        public void ASize_GoesByWhatComesBehindItsKeyPicture(int kbit, double soonest, double latest, int next)
        {
            const int Rate = 1_738_000;
            static double Each(int lines) => PictureLines.Least((lines * 16 / 9, lines), 1, PictureCodec.Hevc);
            var lines = new PictureLines();
            var sent = new PictureRate();
            lines.Guess(1080, Each, Rate, 60, Second);
            Assert.Equal(720, lines.Most);
            int i = 0;
            for (; lines.Most == 720 && i < 3600; i++)
            {
                long now = Second + i * Second / 60;
                sent.CameOut(i == 0 ? 197_000 : 1000 * kbit, sent.Ask(Rate, 60, Second / 60) / 60.0, now, whole: i == 0);
                if (i % 6 == 0) lines.Look(1080, Each, Rate, sent.Lately(now), sent.Over, 60, now, costs: sent.Fresh);
            }
            Assert.InRange(i / 60.0, soonest, latest);
            Assert.Equal(next, lines.Most);
        }

        private static double EachH264(int lines) => PictureLines.Least((lines * 16 / 9, lines), 1, PictureCodec.H264);

        /// <summary>A phone's network carries now more and now less, and the rate
        /// goes up and down with the packets that go again. What counts is whether a
        /// size has enough on the whole. It neither changes with every swing nor
        /// stays because the rate was on its way up at times.</summary>
        [Theory]
        [InlineData(0.8e6, 2.6e6, 540)]                                               // 540 lines need 1.4 Mbit/s
        [InlineData(0.11e6, 0.17e6, 240)]                                             // 360 need 0.31
        [InlineData(4e6, 9e6, 1080)]                                                  // and 1080 need 5.6
        public void ARateThatSwings_CountsOnTheWhole(double low, double high, int most)
        {
            var lines = new PictureLines();
            int changes = 0, before = 1080;
            for (int i = 0; i < 1200; i++)
            {
                double rate = i / 7 % 2 == 0 ? low : high;
                lines.Look(1080, EachH264, rate, rate, 1, 60, (10 + i) * 100 * Millisecond);
                int now = Math.Min(lines.Most, 1080);
                if (i > 100) { Assert.Equal(most, now); changes += now == before ? 0 : 1; }
                before = now;
            }
            Assert.Equal(0, changes);
        }

        /// <summary>A display counts as one with a game on it until it has been
        /// watched. Then a line of text that grows is next to no motion, however
        /// often it does, and a game is all of it. Nothing counts for long after the
        /// last change.</summary>
        [Fact]
        public void WhatADisplayDrawsAnew_IsItsMotion()
        {
            var screen = new ScreenMotion();
            long now = Second;
            void Draw(double part, int often)
            {
                for (long end = now + 6 * Second; now < end; now += Second / often) screen.Drew(part, 1, now);
            }
            Assert.Equal(1, screen.Part);
            Assert.InRange(screen.Often(now), 200, 250);
            Draw(0.01, 17);
            Assert.InRange(screen.Part, 0.0099, 0.0102);
            Assert.InRange(screen.Often(now), 15, 19);
            Draw(1, 60);
            Assert.InRange(screen.Part, 0.99, 1);
            Assert.InRange(screen.Often(now), 57, 63);
            Assert.InRange(screen.Often(now + 4 * Second), 0, 0.1);
        }

        /// <summary>Windows hands over one picture for several that were drawn, and
        /// what each of them drew is added up. Three that drew a quarter of the
        /// display each are a quarter of it, three times. Where Windows does not say
        /// what was drawn, it counts as all of it, however many there were.</summary>
        [Theory]
        [InlineData(1, 0.25, 0.25)]
        [InlineData(3, 0.25, 0.25)]
        [InlineData(3, 1, 1)]
        [InlineData(3, -1, 1)]
        public void SeveralPicturesInOne_CountEachForItself(int times, double drew, double part)
        {
            const uint Width = 1920, Height = 1080;
            using var pictures = new DisplayPictures("");
            foreach (var (name, pixels) in new[] { ("_width", Width), ("_height", Height) })
                typeof(DisplayPictures).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(pictures, pixels);
            long drawn = drew < 0 ? -1 : (long)(times * drew * Width * Height);
            // So often that what the display counted as before is next to nothing.
            for (int i = 0; i < 10_000; i++) DisplayGraphicsCapture.Tell(pictures, drawn, times);
            Assert.InRange(pictures.Motion.Part, part - 0.001, part + 0.02);
        }

        /// <summary>A page of text in which a line grows has all its lines on a thin
        /// line, and keeps them while the encoder sends as much as it may to make it
        /// sharp. In a game the same rate is enough for 240.</summary>
        [Theory]
        [InlineData(0.01, 17, 1080, 1)]
        [InlineData(1, 60, 240, 0)]
        public void ADesktopThatHardlyChanges_HasAllItsLines(double part, double often, int most, int turns)
        {
            var lines = new PictureLines();
            lines.Guess(1080, EachH264, 300_000, 60, Second);
            int changes = 0, before = Math.Min(lines.Most, 1080);
            for (long now = Second; now < 60 * Second; now += 100 * Millisecond)
            {
                lines.Look(1080, EachH264, 300_000, 300_000, 1.5, often, now, part);
                int size = Math.Min(lines.Most, 1080);
                (changes, before) = (changes + (size == before ? 0 : 1), size);
            }
            Assert.Equal((most, turns), (before, changes));
        }

        /// <summary>Something moves in a part of the display, and the line carries
        /// far less than that takes. What the pictures cost says so as well, and
        /// swings around what the display tells, or around twice as much, from which
        /// on it counts more. The picture gets smaller no later than after the time
        /// that both take one after the other.</summary>
        [Theory]
        [InlineData(0.25, 30, 1)]
        [InlineData(0.4, 60, 1)]
        [InlineData(0.9, 60, 1)]
        [InlineData(0.25, 30, 2)]
        [InlineData(0.4, 60, 2)]
        public void WhatThePicturesCost_MaySwingAroundWhatIsTold(double part, double often, double times)
        {
            double told = part * EachH264(1080), rate = 0.4 * told * often;
            double After(Func<int, double> costs)
            {
                var lines = new PictureLines();
                int i = 0;
                for (; lines.Most > 1080 && i < 300; i++) lines.Look(1080, EachH264, rate, rate, 2, often, (10 + i) * 100 * Millisecond, part, null, costs(i));
                return i / 10.0;
            }
            double less = After(_ => 0.8 * times * told), more = After(_ => 1.2 * times * told);
            Assert.InRange(less, 0.5, 9);
            Assert.InRange(more, 0.5, 9);
            Assert.InRange(After(i => (i % 2 == 0 ? 1.2 : 0.8) * times * told), 0.5, less + more);
        }

        /// <summary>The size at the start is a guess for a game, and a page of text
        /// takes far less. So the first one after it comes the sooner the more the
        /// line has for it, after 0.6 seconds at best. That holds only where the line
        /// has enough for all lines, and for no size that was given up
        /// later.</summary>
        /// <param name="times">What the line carries, as a multiple of what all
        /// lines take.</param>
        [Theory]
        [InlineData(20, 0.6, 0.9)]
        [InlineData(1.25, 1, 1.3)]                                                    // 540 lines take a quarter of that
        [InlineData(0.9, 2.5, 2.8)]
        public void TheFirstSizeAfterTheGuess_ComesSooner(double times, double soonest, double latest)
        {
            const double Rate = 1_000_000;
            var lines = new PictureLines();
            long now = Second;
            double UntilMore(double part)
            {
                long since = now;
                for (int had = lines.Most; lines.Most == had && now < since + 60 * Second;) lines.Look(1080, EachH264, Rate, Rate / 10, 1, 17, now += 100 * Millisecond, part);
                return (now - since) / (double)Second;
            }
            lines.Guess(1080, EachH264, Rate, 60, now);
            Assert.Equal(360, lines.Most);
            Assert.InRange(UntilMore(Rate / 1.1 / times / EachH264(1080) / 17), soonest, latest);
            Assert.Equal(int.MaxValue, lines.Most);

            for (long end = now + 20 * Second; now < end;) lines.Look(1080, EachH264, Rate, Rate, 1, 60, now += 100 * Millisecond);
            Assert.Equal(360, lines.Most);
            Assert.InRange(UntilMore(0.01), 2.5, 2.8);
        }

        /// <summary>A game's pictures in H.264 take nearly twice as much as
        /// <see cref="PictureLines.Least"/> says. So 720 lines are lost again and
        /// again, and each time it takes longer until they are back. That says nothing
        /// of another codec. When the viewer picks HEVC, which the line carries, they
        /// are there as soon as ever.</summary>
        [Fact]
        public void WhatOneCodecTook_HoldsNoOtherOneBack()
        {
            const double Rate = 3_000_000;
            static double EachHevc(int lines) => PictureLines.Least((lines * 16 / 9, lines), 1, PictureCodec.Hevc);
            var lines = new PictureLines();
            long now = Second;
            double Until(int most, Func<int, double> each, double times)
            {
                long since = now;
                while (lines.Most != most && now < since + 60 * Second)
                    lines.Look(1080, each, Rate, Rate, 2, 60, now += 100 * Millisecond, 1, null, times * each(Math.Min(lines.Most, 1080)));
                return (now - since) / (double)Second;
            }
            double waited = 0;
            for (int i = 0; i < 4; i++)
            {
                if (i > 0) waited = Until(720, EachH264, 1.8);
                Assert.InRange(Until(540, EachH264, 1.8), 0.5, 3);
            }
            Assert.InRange(waited, 10, 16);
            Assert.InRange(Until(720, EachHevc, 0.9), 2, 4);
        }

        /// <summary>A game draws its menu again and again although it stands still.
        /// Then more lines are only a try, and one that was too much makes the wait
        /// for the next one twice as long. So a menu in which something moves now and
        /// then does not go up and down all the time.</summary>
        [Fact]
        public void ATryThatWasTooMuch_ComesAgainLater()
        {
            var lines = new PictureLines();
            var up = new List<double>();
            long now = Second;
            lines.Guess(1080, EachH264, 300_000, 60, now);
            for (long since = now; now < 200 * Second; now += 100 * Millisecond)
            {
                bool large = lines.Most >= 1080;                                          // what moves costs too much at that size
                lines.Look(1080, EachH264, 300_000, large ? 300_000 : 50_000, 1, 60, now);
                if (!large && lines.Most >= 1080) up.Add((now - since) / (double)Second);
                if (large) since = now;
            }
            Assert.InRange(up[0], 4.8, 5.3);
            Assert.InRange(up[1], 9.8, 10.3);
            Assert.InRange(up[2], 19.8, 20.3);
            Assert.InRange(up[3], 39.8, 40.3);
            Assert.InRange(up[4], 59.8, 60.3);
        }

        /// <summary>A larger size begins with a key picture, and nothing else comes
        /// until the line has carried that one. So a size waits for a line that has
        /// room for it, and a smaller one that fits comes meanwhile.</summary>
        [Fact]
        public void ALargerSize_WaitsUntilItsKeyPictureFits()
        {
            var lines = new PictureLines();
            long now = Second;
            lines.Guess(1080, EachH264, 100_000, 60, now);
            Assert.Equal(240, lines.Most);
            int After(double seconds, int fits)
            {
                for (long end = now + (long)(seconds * Second); now < end; now += 100 * Millisecond)
                    lines.Look(1080, EachH264, 100_000, 10_000, 1, 10, now, 0.01, n => n <= fits);
                return Math.Min(lines.Most, 1080);
            }
            Assert.Equal(240, After(20, 240));
            Assert.Equal(720, After(1, 720));
            Assert.Equal(720, After(20, 720));
            Assert.Equal(1080, After(1, 1080));
        }

        /// <summary>No picture goes out while the line is taken. But what stands in
        /// it may be given up, so it is looked at again soon.</summary>
        [Fact]
        public void ALineThatIsTaken_IsLookedAtAgainSoon()
        {
            var pace = new PicturePace();
            pace.Wait(20 * Millisecond, Second);
            Assert.Equal(Second + 20 * Millisecond, pace.Due);
            pace.Wait(3 * Second, Second);
            Assert.Equal(Second + 50 * Millisecond, pace.Due);
            pace.Wait(0, Second);
            Assert.Equal(Second + Millisecond, pace.Due);
        }

        /// <summary>A far way begins with as many lines as the guessed rate is
        /// enough for. On a thin one they come less often too, ten times a second at
        /// least.</summary>
        [Theory]
        [InlineData(20e6, 1080, 60)]
        [InlineData(1.7e6, 540, 60)]
        [InlineData(0.4e6, 360, 30)]
        [InlineData(0.1e6, 240, 21.7)]
        [InlineData(0.02e6, 240, 10)]
        public void AGuess_TakesTheLinesItIsEnoughFor(double rate, int most, double often)
        {
            var lines = new PictureLines();
            lines.Guess(1080, EachH264, rate, 60, Second);
            Assert.Equal(most, Math.Min(lines.Most, 1080));
            Assert.InRange(lines.Often(60), often - 0.1, often + 0.1);
        }

        /// <summary>On a thin line pictures of 240 lines come as often as the rate
        /// is enough for. What was picked by hand stays, and the other one of the two
        /// gives way: all lines ten times a second, or few lines as often as was
        /// picked.</summary>
        [Theory]
        [InlineData(false, false, 240, 13)]
        [InlineData(true, false, 1080, 10)]
        [InlineData(false, true, 240, 60)]
        [InlineData(true, true, 1080, 60)]
        public void WhatWasPicked_Stays(bool pickedLines, bool pickedOften, int most, double often)
        {
            var lines = new PictureLines { PickedLines = pickedLines, PickedOften = pickedOften };
            for (long now = Second; now < 30 * Second; now += 100 * Millisecond) lines.Look(1080, EachH264, 60_000, 60_000, 1, 60, now);
            Assert.Equal(most, Math.Min(lines.Most, 1080));
            Assert.InRange(lines.Often(60), often - 0.1, often + 0.1);
        }

        /// <summary>A picture that waits for a full line sends nothing either. That
        /// is no still screen, which would have all its lines back after five
        /// seconds.</summary>
        [Theory]
        [InlineData(true, 240)]
        [InlineData(false, 1080)]
        public void APictureThatWaits_IsNoStillScreen(bool waits, int most)
        {
            var lines = new PictureLines();
            long now = Second;
            for (; now < 20 * Second; now += 100 * Millisecond) lines.Look(1080, EachH264, 100_000, 100_000, 1, 60, now);
            Assert.Equal(240, lines.Most);
            for (; now < 30 * Second; now += 100 * Millisecond)
            {
                if (waits) lines.Held(now - 50 * Millisecond);
                lines.Look(1080, EachH264, 100_000, 0, 1, 60, now);
            }
            Assert.Equal(most, Math.Min(lines.Most, 1080));
        }

        /// <summary>Over a far way the picture after the first one waits until the
        /// first one has told how much the way carries, for two seconds at most.
        /// Then it has the lines for that at once.</summary>
        [Fact]
        public void TheSecondPicture_WaitsForWhatTheFirstOneTells()
        {
            var way = new RateControl(50_000_000, RateControl.FirstRate);
            way.Expect(300 * Millisecond);
            var lines = new PictureLines();
            void Follow(long at) => lines.Follow(way, 1080, EachH264, 60, null, new ScreenMotion(), at);
            Follow(Second);
            Assert.Equal(540, lines.Most);
            Assert.False(lines.WaitsForTheWay(way, Second));                         // the first one goes
            lines.Went(Second);
            Assert.True(lines.WaitsForTheWay(way, Second + 1900 * Millisecond));
            Assert.False(lines.WaitsForTheWay(way, Second + 2000 * Millisecond));

            // Twelve packets that left together came at 40 Mbit/s.
            var list = new List<PacketArrival>();
            for (ushort i = 0; i < 12; i++)
            {
                way.OnSent(i, 1200, false, Second);
                list.Add(new(i, true, (uint)((Second + 150 * Millisecond + i * 1258L * 8 * Second / 40_000_000) / 2500)));
            }
            way.OnArrivals(list, Second + 300 * Millisecond);
            Assert.False(lines.WaitsForTheWay(way, Second + 301 * Millisecond));
            Follow(Second + 301 * Millisecond);
            Assert.Equal(int.MaxValue, lines.Most);
        }

        /// <summary>A first picture of a few KB goes again to show how fast the way
        /// is. That leaves less for the next one and tells nothing yet, so the size
        /// stays until the report is here.</summary>
        [Fact]
        public void AFirstPictureThatGoesAgain_ChangesNoSize()
        {
            var way = new RateControl(50_000_000, RateControl.FirstRate);
            way.Expect(300 * Millisecond);
            var lines = new PictureLines();
            void Follow(long at) => lines.Follow(way, 1080, n => PictureLines.Least((n * 16 / 9, n), 1, PictureCodec.Hevc), 60, null, new ScreenMotion(), at);
            Follow(Second);
            Assert.Equal(720, lines.Most);
            lines.Went(Second);
            for (ushort i = 0; i < 12; i++) way.OnSent(i, 1200, i >= 6, Second + i);
            Follow(Second + 20 * Millisecond);
            Assert.Equal(720, lines.Most);
        }

        /// <summary>A picture that comes late because few of them are made has all
        /// the bits of the time since the last one. A usual encoder would give it
        /// two shares of the rate at most.</summary>
        [Fact]
        public void APictureOfFew_HasTheBitsOfItsTime()
        {
            var rate = new PictureRate();
            Assert.Equal(200_000, rate.Ask(100_000, 60, 100 * Millisecond));
            Assert.Equal(600_000, rate.Ask(100_000, 60, 100 * Millisecond, 10));
            Assert.Equal(720_000, rate.Ask(100_000, 60, Second, 10));                // after a rest it is no burst
            Assert.Equal(100_000, rate.Ask(100_000, 60, 10 * Millisecond, 60));
        }

        /// <summary>libwebrtc gives a picture of 720 lines 1.5 Mbit/s at least in
        /// H.264 and 1 in HEVC, and one of 1080 lines 2.5 and 1.5, at 30 pictures
        /// a second. One number for each pixel lies between the two.</summary>
        [Theory]
        [InlineData(PictureCodec.H264, 1.5e6, 2.5e6)]
        [InlineData(PictureCodec.Hevc, 1e6, 1.5e6)]
        public void TheLeastRate_IsLowerInHevc(PictureCodec codec, double small, double large)
        {
            Assert.InRange(PictureLines.Least((1280, 720), 30, codec), 0.75 * small, small);
            Assert.InRange(PictureLines.Least((1920, 1080), 30, codec), large, 1.2 * large);
        }

        /// <summary>An encoder that takes a number and no rate. Six steps halve
        /// a picture's bytes. A repeat costs something only when it is finer
        /// than the last one, and a picture of a motion costs more when it
        /// is.</summary>
        private sealed class NumberedEncoder
        {
            private const int Pixels = 1280 * 720;
            private readonly PictureQp _rule = new(Pixels);
            public double Moving = 0.16 * Pixels;
            public readonly List<int> Numbers = new() { PictureQp.Coarsest };

            public double Give(double share, bool key = false, bool fresh = true)
            {
                int number = _rule.Next(share, key, fresh), finer = Math.Max(0, Numbers[^1] - number);
                Assert.True(key || finer <= PictureQp.LargestStep);
                double cost = key ? 1.4 * Pixels : fresh ? Moving * (1 + 0.3 * finer) : 0.15 * Pixels * finer;
                int bytes = 100 + (int)(cost * Math.Pow(2, -number / 6.0));
                _rule.Took(bytes, number, share, key, fresh);
                Numbers.Add(number);
                return bytes / share;
            }

            public double[] Move(double share, int pictures) => Enumerable.Range(0, pictures).Select(_ => Give(share)).ToArray();
        }

        /// <summary>Where the processor encodes, each picture is as coarse as
        /// the network asks for. A slower one is served from the next picture
        /// on, and a faster one within half a second. A key frame costs four
        /// pictures and no quality after it.</summary>
        [Fact]
        public void ThePicturesOfAMotion_TakeWhatTheNetworkCarries()
        {
            const double Share = 4e6 / 8 / 60;
            var encoder = new NumberedEncoder();
            Assert.InRange(encoder.Give(Share, key: true), 2, 4);
            encoder.Move(Share, 60);
            var steady = encoder.Move(Share, 120);
            Assert.InRange(steady.Average(), 0.85, 1.05);
            Assert.InRange(steady.Max(), 0, 1.5);

            Assert.InRange(encoder.Move(Share / 3, 120).Max(), 0, 1.5);
            encoder.Move(Share, 30);
            Assert.InRange(encoder.Move(Share, 60).Average(), 0.85, 1.05);

            int before = encoder.Numbers[^1];
            Assert.InRange(encoder.Give(Share, key: true), 2, 4.1);
            Assert.InRange(encoder.Move(Share, 15).Max(), 0, 1.5);
            Assert.InRange(encoder.Numbers[^1], 0, before + 1);

            // A network that carries next to nothing gets fewer pictures and none that falls apart.
            encoder.Move(100, 30);
            Assert.Equal(PictureQp.Coarsest, encoder.Numbers.Max());
        }

        /// <summary>A network that carries next to nothing gets the coarsest
        /// pictures of the codec, which are coarser in HEVC.</summary>
        [Theory]
        [InlineData(PictureQp.Coarsest)]
        [InlineData(PictureQp.CoarsestHevc)]
        public void NoPictureIsCoarser_ThanItsCodecAllows(int coarsest)
        {
            var rule = new PictureQp(1280 * 720, coarsest);
            Assert.Equal(coarsest, rule.Next(100, key: true, fresh: true));
            rule.Took(9000, coarsest, 100, key: true, fresh: true);
            Assert.Equal(coarsest, rule.Next(100, key: false, fresh: true));
        }

        /// <summary>A screen that comes to rest gets sharper with every repeat,
        /// up to the finest. The first picture of the next motion is no burst.
        /// Another scene after a calm one holds the picture up for a fifth of a
        /// second at most.</summary>
        [Fact]
        public void AStillPicture_GetsSharper_AndTheNextMotionIsNoBurst()
        {
            const double Share = 4e6 / 8 / 60;
            var encoder = new NumberedEncoder();
            encoder.Give(Share, key: true);
            encoder.Move(Share, 60);
            int repeats = 0;
            for (; encoder.Numbers[^1] > PictureQp.Finest; repeats++)
            {
                Assert.InRange(encoder.Give(Share, fresh: false), 0.05, 4);
                Assert.True(encoder.Numbers[^1] < encoder.Numbers[^2]);
            }
            Assert.InRange(repeats, 1, 18);
            for (int i = 0; i < 100; i++) encoder.Give(Share, fresh: false);
            Assert.InRange(encoder.Give(Share), 0, 1.3);

            encoder.Moving /= 20;
            encoder.Move(Share, 300);
            encoder.Moving = 1.4 * 1280 * 720;
            Assert.InRange(encoder.Give(Share), 4, 12.5);
        }

        /// <summary>The processor gets half the pictures or half the lines of
        /// what a graphics card does.</summary>
        [Fact]
        public void TheProcessor_EncodesLessThanTheCard()
        {
            foreach (var quality in Enum.GetValues<RemotePlayQuality>())
            {
                QualityLimits card = QualityLimits.Of(quality), processor = QualityLimits.OnProcessor(quality);
                Assert.True(processor.Lines <= card.Lines && processor.Fps <= card.Fps && processor.Rate <= card.Rate);
                Assert.InRange((long)processor.Lines * processor.Lines * 16 / 9 * processor.Fps, 1, 1920L * 1080 * 30);
            }
            // Who picks 60 pictures a second by hand gets them at 1080 lines too, and no more.
            Assert.Equal(QualityLimits.OnProcessor(RemotePlayQuality.Best) with { Fps = 60 }, QualityLimits.OnProcessor(RemotePlayQuality.Best, picked: true));
        }

        // ─────────────────────────────────────────────
        //  What a key frame says first
        // ─────────────────────────────────────────────

        /// <summary>The set as NVIDIA's encoder and Windows' own wrote it, and
        /// the one a viewer gets, which FFmpeg reads as BT.709 with no picture
        /// held back. Nothing else of the picture changes.</summary>
        [Theory]
        [InlineData("6764002AAC2B403C0113F2E02D4040405000003E80001D4C00F1C2AA", "6764002AAC2B403C0113F2CD40404041B41108D4")]
        [InlineData("6764002AAC2B403C0113F2E022000003000200000300F01B41108D40", "6764002AAC2B403C0113F2CD40404041B41108D4")]
        [InlineData("6742C02095A014016EC05A808080A000007D00003A9801E38554", "6742C02095A014016E9A80808083682211A8")]
        [InlineData("6742C02095A014016EC044000003000400000301E03682211A80", "6742C02095A014016E9A80808083682211A8")]
        public void EveryEncodersKeyFrame_SaysTheSame(string set, string completed)
        {
            const string Start = "000001", LongStart = "00000001", Delimiter = "0910", Second = "68EE3CB0", KeySlice = "65B8047F8D", Slice = "419A0203";
            byte[] picture = Convert.FromHexString(LongStart + Delimiter + LongStart + set + LongStart + Second + Start + KeySlice);
            Assert.True(H264Headers.StartWith(picture));
            Assert.Equal(LongStart + Delimiter + LongStart + completed + LongStart + Second + Start + KeySlice, Convert.ToHexString(H264Headers.Complete(picture)));

            byte[] later = Convert.FromHexString(LongStart + Delimiter + Start + Slice);
            Assert.False(H264Headers.StartWith(later));
            Assert.Equal(later, H264Headers.Complete(later).ToArray());
        }

        /// <summary>The same for the sets no encoder here has written yet: no
        /// last part at all, scaling lists, fields, a cut picture, the pictures'
        /// order told in advance, and a number with so many zeros that the bytes
        /// need a 3 between them.</summary>
        [Theory]
        [InlineData(66, false, false)]
        [InlineData(77, true, false)]
        [InlineData(100, false, true)]
        [InlineData(100, true, true)]
        public void ASetOfAnotherKind_IsReadToItsEnd(int profile, bool advance, bool lists)
        {
            static string Bits(long value, int count) => Convert.ToString(value, 2).PadLeft(count, '0');
            static string Number(int value) => new string('0', Bits(value + 1, 1).Length - 1) + Bits(value + 1, 1);
            static string Bytes(string bits)
            {
                bits += "1";
                bits = bits.PadRight((bits.Length + 7) / 8 * 8, '0');
                string bytes = string.Concat(Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2).ToString("X2")));
                for (int i = 0; i + 6 <= bytes.Length; i += 2)
                    if (bytes.Substring(i, 5) == "00000" && bytes[i + 5] <= '3') bytes = bytes.Insert(i + 4, "03");
                return bytes;
            }

            const int References = 3;
            string head = Bits(0x67, 8) + Bits(profile, 8) + Bits(0, 8) + Bits(41, 8) + Number(0);
            if (profile == 100)
            {
                head += Number(1) + Number(0) + Number(0) + "0" + (lists ? "1" : "0");
                // The first list has sixteen steps of +1, the second stops at its first step, the last has 64 steps of -1 and +1.
                if (lists) head += "1" + string.Concat(Enumerable.Repeat(Number(1), 16)) + "1" + Number(16) + "00000" + "1" + string.Concat(Enumerable.Repeat(Number(2) + Number(1), 32));
            }
            head += Number(4) + (advance ? Number(1) + "0" + Number(0) + Number(0) + Number(2) + Number(65535) + Number(65535) : Number(0) + Number(4));
            head += Number(References) + "0" + Number(119) + Number(33) + "0" + "1" + "1" + "1" + Number(0) + Number(0) + Number(0) + Number(2);

            // ITU-T H.264, E.1.1: present, no shape, no overscan, a signal that is unnamed, limited and BT.709 three times,
            // five things that are not there, and the limits: 2, 1, 16, 16, no reordering, as many pictures as references.
            string end = "1" + "0" + "0" + "1" + "101" + "0" + "1" + "000000010000000100000001" + "00000" + "1" + "1" + Number(2) + Number(1) + Number(16) + Number(16) + Number(0) + Number(References);
            const string Start = "000001", KeySlice = "65B8047F8D";
            foreach (string former in new[] { "0", "1" + "0" + "0" + "0" + "0" + "0" + "0" + "0" + "0" + "0" })
                Assert.Equal(Start + Bytes(head + end) + Start + KeySlice, Convert.ToHexString(H264Headers.Complete(Convert.FromHexString(Start + Bytes(head + former) + Start + KeySlice))));
        }

        // ─────────────────────────────────────────────
        //  From a pick to a viewer
        // ─────────────────────────────────────────────

        internal sealed class NoPath : IRtpPath
        {
            public int MaxPacket => 1200;
            public void SendRtp(byte[] packet, int length) { }
            public void SendRtcp(byte[] packet, int length) { }
        }

        /// <summary>What a device picks reaches its viewer. Another display
        /// takes another viewer and ends the one before, which is also what
        /// happens when its display is unplugged: the main one takes its place.
        /// The end hangs up once, and nothing starts after it.</summary>
        [Fact]
        public void APick_LeadsToItsDisplay()
        {
            var displays = new List<RemotePlayDisplay> { new(@"\\.\DISPLAY1", 2560, 1600, true), new(@"\\.\DISPLAY2", 1920, 1080, false) };
            var shown = new List<(string Display, StreamViewer Viewer)>();
            var host = new RemotePlayHost(new RemotePlaySessions(new RemotePlayStore()), () => displays, (display, viewer) => shown.Add((display, viewer)));
            int hungUp = 0;
            RemotePlayEnd? failed = null;
            var plan = new MediaPlan { Video = 96, VideoExtensions = new RtpExtensions(1, 0, 0, null) };
            bool held = false;
            var stream = new RemotePlayStream(host, new NoPath(), () => hungUp++, plan, "640c", new LinkStreamWish(0, 2532, 1170, 60)) { Failed = why => failed = why, Held = on => held = on };
            StreamViewer Last(int count, string display)
            {
                Assert.Equal((count, display), (shown.Count, shown[^1].Display));
                Assert.Equal(count - 1, shown.Count(s => s.Viewer.Ended));
                return shown[^1].Viewer;
            }

            stream.See(new RemotePlayView { Quality = RemotePlayQuality.Best, Display = @"\\.\display2", Pointer = 2 });
            var second = Last(1, @"\\.\DISPLAY2");
            Assert.Equal(new StreamWish(RemotePlayQuality.Best, 2532, 1170, 60, 2), second.Wish);
            Assert.True(second.Starting);
            stream.Start();
            Assert.False(second.Starting);
            int wakes = 0;
            second.Wake = () => wakes++;
            stream.See(new RemotePlayView { Quality = RemotePlayQuality.Fastest, Display = @"\\.\DISPLAY2" });
            Assert.Equal((RemotePlayQuality.Fastest, 1), (Last(1, @"\\.\DISPLAY2").Wish.Quality, wakes));

            stream.Rest(true);
            Assert.True(second.Resting);
            stream.See(new RemotePlayView());
            var main = Last(2, @"\\.\DISPLAY1");
            Assert.Equal((true, false), (main.Resting, main.Starting));
            stream.Rest(false);
            Assert.False(main.Resting);

            stream.See(new RemotePlayView { Display = @"\\.\DISPLAY2" });
            var third = Last(3, @"\\.\DISPLAY2");
            third.DisplaysChanged();
            Last(3, @"\\.\DISPLAY2");
            displays.RemoveAt(1);
            third.DisplaysChanged();
            var instead = Last(4, @"\\.\DISPLAY1");
            displays.Clear();
            instead.DisplaysChanged();
            instead = Last(5, "");
            displays.Add(new(@"\\.\DISPLAY2", 1920, 1080, true));
            instead.DisplaysChanged();
            instead = Last(6, @"\\.\DISPLAY2");

            instead.Held(true);
            Assert.True(held);
            third.Failed(RemotePlayEnd.Failed);
            Assert.Null(failed); // what becomes of a display the device has left is nothing to it
            instead.Failed(RemotePlayEnd.NoScreen);
            Assert.Equal(RemotePlayEnd.NoScreen, failed);
            stream.End();
            stream.End();
            stream.See(new RemotePlayView());
            Assert.Equal((1, 6, true), (hungUp, shown.Count, instead.Ended));
        }

        /// <summary>The device's room can change, and so can what it decodes. The
        /// pictures a second stay when it names none. HEVC counts only where the
        /// connection has a number for it.</summary>
        [Theory]
        [InlineData(99)]
        [InlineData(-1)]
        public void AnotherRoom_ReachesTheViewer(int type)
        {
            LinkCodec hevc = new(PictureCodec.Hevc, 4096, 2176), h264 = new(PictureCodec.H264, 4096, 2304);
            StreamViewer viewer = null;
            var host = new RemotePlayHost(new RemotePlaySessions(new RemotePlayStore()), () => new[] { new RemotePlayDisplay(@"\\.\DISPLAY1", 2560, 1600, true) }, (_, shown) => viewer = shown);
            var plan = new MediaPlan { Video = 96, Hevc = type, VideoExtensions = new RtpExtensions(1, 0, 0, null) };
            var stream = new RemotePlayStream(host, new NoPath(), () => { }, plan, "640c", new LinkStreamWish(0, 1920, 1080, 120) { Codecs = [hevc, h264] });
            void Fits(int width, int height, int rate, int fps, params LinkCodec[] codecs)
            {
                stream.Fit(new LinkStreamWish(0, width, height, rate) { Codecs = codecs });
                if (viewer == null) stream.See(new RemotePlayView()); // the first room may change before anything is picked
                Assert.Equal(new StreamWish(RemotePlayQuality.Balanced, width, height, fps, 1) { Hevc = codecs[0] == hevc && type >= 0 ? hevc : null, H264 = h264 }, viewer.Wish);
            }
            Fits(1280, 800, 0, 120, hevc, h264);
            Fits(1024, 640, 60, 60, hevc, h264);
            Fits(1024, 640, 0, 60, h264);
            stream.End();
        }

        /// <summary>A PadForge up to 7.1.1 asks for as many pictures as its display
        /// shows, since no PC sent more than 120 then. When it does not keep up it has
        /// one step down, to 60. So 120 is the most it gets. It is known by the sound:
        /// it does not say how much of it fits into one packet. A browser does not
        /// either, and gets what it asks for.</summary>
        [Theory]
        [InlineData(true, 1, 240, 120)]
        [InlineData(true, 1, 75, 75)]
        [InlineData(true, 4, 240, 240)]
        [InlineData(false, 1, 240, 240)]
        public void AnOlderLinkedPc_GetsAsManyPicturesAsItWasMadeFor(bool linked, int soundFrames, double rate, int fps)
        {
            StreamViewer viewer = null;
            var host = new RemotePlayHost(new RemotePlaySessions(new RemotePlayStore()), () => new[] { new RemotePlayDisplay(@"\\.\DISPLAY1", 2560, 1600, true) }, (_, shown) => viewer = shown);
            var plan = new MediaPlan { Video = 96, VideoExtensions = new RtpExtensions(1, 0, 0, null) };
            var room = new LinkStreamWish(0, 1920, 1080, rate) { SoundFrames = soundFrames };
            var stream = new RemotePlayStream(host, new NoPath(), () => { }, plan, "640c", room, linked);
            stream.See(new RemotePlayView());
            Assert.Equal(fps, viewer.Wish.Fps);
            // Another size names no rate, and the one before stays.
            stream.Fit(room with { Width = 1280, Height = 720, Rate = 0 });
            Assert.Equal((1280, fps), (viewer.Wish.Long, viewer.Wish.Fps));
            stream.End();
        }

        /// <summary>A display's thread ends with the last viewer. The stream
        /// takes no other one then, so the next viewer gets a stream of its
        /// own.</summary>
        [Fact]
        public void ADisplaysStream_EndsWithItsLastViewer()
        {
            using var sender = new MediaSender(new NoPath(), new MediaPlan { Video = 96, VideoExtensions = new RtpExtensions(1, 0, 0, null) }, new RateControl(8_000_000, 8_000_000));
            StreamViewer Viewer() => new(sender, "640c", new StreamWish(RemotePlayQuality.Balanced, 1920, 1080, 60, 1));
            var stream = new DisplayStream("");
            StreamViewer first = Viewer(), second = Viewer(), late = Viewer();
            Assert.True(stream.Add(first));
            Assert.True(stream.Add(second));
            first.End();
            Thread.Sleep(50);
            second.Resting = true;
            var third = Viewer();
            Assert.True(stream.Add(third));
            second.End();
            third.End();
            Assert.True(SpinWait.SpinUntil(() =>
            {
                if (!stream.Add(late)) return true;
                late.End();
                late = Viewer();
                Thread.Sleep(5);
                return false;
            }, TimeSpan.FromSeconds(20)));
        }

        /// <summary>The graphics card lets PadForge's work ahead of the game's
        /// only while somebody looks. A phone can lie in the dark for hours, and
        /// then the game comes first, as it does when nobody watches.</summary>
        [Fact]
        public void WhileNobodyLooks_TheGameComesFirst()
        {
            static bool Hurries() => (int)typeof(DisplayStream).GetField("s_running", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null) > 0;
            static void Until(Func<bool> done) => Assert.True(SpinWait.SpinUntil(done, 10_000));
            using var sender = new MediaSender(new NoPath(), new MediaPlan { Video = 96, VideoExtensions = new RtpExtensions(1, 0, 0, null) }, new RateControl(8_000_000, 8_000_000));
            var viewer = new StreamViewer(sender, "640c", new StreamWish(RemotePlayQuality.Balanced, 1920, 1080, 60, 1));
            Until(() => !Hurries());
            Assert.True(new DisplayStream("").Add(viewer));
            try
            {
                Until(Hurries);
                viewer.Resting = true;
                Until(() => !Hurries());
                viewer.Resting = false;
                Until(Hurries);
            }
            finally { viewer.End(); }
            Until(() => !Hurries());
        }

        /// <summary>No test has the PC's graphics card encode or decode. What
        /// goes over the processor is Windows' own.</summary>
        [Fact]
        public void ATestHost_HasNoGraphicsCardForVideo()
        {
            using var gpu = Card.Renderer();
            foreach (var codec in Enum.GetValues<PictureCodec>()) Assert.Equal(0, MediaFoundation.FindHardwareEncoder(gpu.Luid, codec));
            Assert.Equal(default, HevcDecoder.Most(gpu));
            nint decoder = MediaFoundation.OwnDecoder();
            Assert.Throws<InvalidOperationException>(() => MediaFoundation.UseCard(decoder, gpu));
            Marshal.Release(decoder);
        }

        /// <summary>What a driver is known to get wrong goes by the card's maker, its
        /// model and the driver's version. Windows' software renderer has the same
        /// two numbers on every PC. Windows packs a version into one
        /// number.</summary>
        [Fact]
        public void ACard_SaysWhatItIs()
        {
            const uint Microsoft = 0x1414, SoftwareRenderer = 0x8C;
            using var gpu = Card.Renderer();
            using var same = gpu.Share();
            Assert.Equal((Microsoft, SoftwareRenderer), (gpu.Card.Maker, gpu.Card.Model));
            Assert.Equal((gpu.Luid, gpu.Card), (same.Luid, same.Card));
            Assert.Equal(new Version(32, 0, 101, 5762), StreamGpu.VersionOf(0x0020_0000_0065_1682));
        }

        /// <summary>Whoever lets go of a device learns whether its own work ended it:
        /// it hung the card, or the driver failed at it. A driver that was updated
        /// and a card that another program hung are no fault of it, and one that
        /// works has none.</summary>
        [Theory]
        [InlineData(0x887A0006u, true)]  // DXGI_ERROR_DEVICE_HUNG
        [InlineData(0x887A0020u, true)]  // DXGI_ERROR_DRIVER_INTERNAL_ERROR
        [InlineData(0x887A0005u, false)] // DXGI_ERROR_DEVICE_REMOVED
        [InlineData(0x887A0007u, false)] // DXGI_ERROR_DEVICE_RESET
        [InlineData(0u, false)]
        public void ADevice_SaysWhetherItHungTheCard(uint reason, bool hung)
        {
            using var gpu = Card.Renderer();
            using var device = new LostCard(gpu) { By = unchecked((int)reason), Lost = true };
            Assert.False(device.Gpu.Hung);
            device.Gpu.Dispose();
            Assert.Equal((hung, 0), (device.Gpu.Hung, device.Held));
        }

        // ─────────────────────────────────────────────
        //  The drawing
        // ─────────────────────────────────────────────

        /// <summary>A decoder's surface is larger than the picture on it, which may
        /// begin some pixels inside. Only the picture is copied.</summary>
        [Fact]
        public void APartOfATexture_IsCopied()
        {
            const int Across = 16, Down = 8, X = 6, Y = 4, Width = 4, Height = 2;
            using var card = new Card();
            nint from = card.Texture(Across, Down, Enumerable.Range(0, Across * Down).Select(i => (uint)i).ToArray()), to = card.Texture(Width, Height);
            card.Gpu.Copy(from, 0, X, Y, Width, Height, to);
            Assert.Equal(Enumerable.Range(0, Width * Height).Select(i => (uint)((Y + i / Width) * Across + X + i % Width)), card.Read(to, Width, Height));
        }

        /// <summary>A turned display comes out upright, and at its own size
        /// every pixel is what it was.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void ATurnedDisplay_ComesOutUpright(int turn)
        {
            const int w = 64, h = 40;
            var random = new Random(turn);
            var page = Enumerable.Range(0, w * h).Select(_ => 0xFF000000 | (uint)random.Next(0x1000000)).ToArray();
            var (tw, th) = turn is 2 or 4 ? (h, w) : (w, h);
            var right = new uint[w * h];
            for (int sy = 0; sy < h; sy++)
                for (int sx = 0; sx < w; sx++)
                {
                    var (x, y) = turn switch { 2 => (tw - 1 - sy, sx), 3 => (w - 1 - sx, h - 1 - sy), 4 => (sy, th - 1 - sx), _ => (sx, sy) };
                    right[y * tw + x] = page[sy * w + sx];
                }
            using var card = new Card();
            nint target = card.Texture(tw, th);
            card.Work.Scene(card.Texture(w, h, page), target, tw, th, false, turn, 0);
            Assert.Equal(right, card.Read(target, tw, th));
        }

        /// <summary>Lines of one pixel, as small text has them, become an even
        /// gray in a smaller picture. None of them is skipped.</summary>
        [Theory]
        [InlineData(0.45)]
        [InlineData(0.6)]
        [InlineData(0.675)]
        public void FineLines_AreAllInASmallerPicture(double scale)
        {
            const int w = 400, h = 40;
            int tw = (int)(w * scale), th = (int)(h * scale);
            var stripes = Enumerable.Range(0, w * h).Select(i => i % w % 2 == 0 ? 0xFFFFFFFF : 0xFF000000).ToArray();
            using var card = new Card();
            nint target = card.Texture(tw, th);
            card.Work.Scene(card.Texture(w, h, stripes), target, tw, th, true, 1, 0);
            var got = card.Read(target, tw, th);
            // The last column's samples reach past the edge.
            for (int x = 1; x < tw - 1; x++) Assert.InRange((int)(got[th / 2 * tw + x] & 0xFF), 70, 185);
        }

        /// <summary>On an HDR display every gray of the desktop comes out as it
        /// is, and anything brighter as white.</summary>
        [Fact]
        public void AnHdrDesktop_KeepsItsColors()
        {
            const int n = 262;
            const float white = 240;
            var line = new Half[n * 4];
            for (int i = 0; i < n; i++)
            {
                double c = i / 255.0, light = i > 255 ? 1 + (i - 255) * 0.5 : c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
                line.AsSpan(i * 4, 3).Fill((Half)(light * white / 80));
                line[i * 4 + 3] = (Half)1f;
            }
            using var card = new Card();
            nint picture = card.Texture(n, 1, MemoryMarshal.Cast<Half, uint>(line).ToArray(), ScreenDxgi.FORMAT_R16G16B16A16_FLOAT), target = card.Texture(n, 1);
            card.Work.Scene(picture, target, n, 1, false, 1, white);
            Assert.Equal(Enumerable.Range(0, n).Select(i => 0xFF000000 | (uint)Math.Min(i, 255) * 0x010101), card.Read(target, n, 1));
        }

        /// <summary>Windows' three kinds of pointer, at one, two and a half and
        /// five times their size over four grounds: opaque, see-through and
        /// inverting parts, and nothing beside them.</summary>
        [Fact]
        public void EveryKindOfPointer_IsDrawnAtEverySize()
        {
            const int s = 32, w = 400, h = 240;
            // Four stripes each. Monochrome: black, white, clear and inverting, the AND bits above the XOR bits.
            var mono = new byte[4 * s * 2];
            for (int y = 0; y < s; y++) mono[y * 4 + 2] = mono[y * 4 + 3] = mono[(y + s) * 4 + 1] = mono[(y + s) * 4 + 3] = 0xFF;
            static byte[] Stripes(params uint[] four)
                => MemoryMarshal.AsBytes(Enumerable.Range(0, s * s).Select(i => four[i % s / 8]).ToArray().AsSpan()).ToArray();
            static uint Mix(uint ground, uint over, double alpha)
                => new[] { 0, 8, 16 }.Aggregate(0u, (all, k) => all | (uint)Math.Round((over >> k & 0xFF) * alpha + (ground >> k & 0xFF) * (1 - alpha)) << k);
            var kinds = new (int Type, int Height, int Pitch, byte[] Data, Func<uint, uint[]> Right)[]
            {
                (1, s * 2, 4, mono, g => [0, 0xFFFFFF, g, ~g & 0xFFFFFF]),
                (2, s, s * 4, Stripes(0xFFFFFFFF, 0x80FF0000, 0x400000FF, 0), g => [0xFFFFFF, Mix(g, 0xFF0000, 128 / 255.0), Mix(g, 0x0000FF, 64 / 255.0), g]),
                (4, s, s * 4, Stripes(0x00FF8000, 0, 0xFFFFFFFF, 0xFF000000), g => [0xFF8000, 0, ~g & 0xFFFFFF, g]),
            };
            using var card = new Card();
            foreach (var kind in kinds)
            {
                var (colors, invert, iw, ih) = PictureWork.Split(kind.Type, s, kind.Height, kind.Pitch, kind.Data);
                Assert.Equal((s, s, kind.Type == 2), (iw, ih, invert == null));
                nint over = card.Texture(iw, ih, colors), turns = invert == null ? 0 : card.Texture(iw, ih, invert);
                foreach (float size in new[] { 1f, 2.5f, 5f })
                    foreach (uint ground in new uint[] { 0, 0xFFFFFF, 0x404040, 0x2060C0 })
                    {
                        nint target = card.Texture(w, h, Enumerable.Repeat(0xFF000000 | ground, w * h).ToArray());
                        var at = PictureWork.PointerPlace(60, 40, 4, 6, iw, ih, 1, size);
                        card.Work.Pointer(over, turns, target, w, h, at);
                        var got = card.Read(target, w, h);
                        var right = kind.Right(ground);
                        for (int stripe = 0; stripe < 4; stripe++)
                        {
                            uint pixel = got[(int)(at.Y + at.Height / 2) * w + (int)(at.X + at.Width * (stripe + 0.5f) / 4)];
                            foreach (int k in new[] { 0, 8, 16 }) Assert.InRange((int)(pixel >> k & 0xFF) - (int)(right[stripe] >> k & 0xFF), -1, 1);
                        }
                        Assert.Equal(0xFF000000 | ground, got[5 * w + 5]);
                    }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IconInfo { public int IsIcon, HotX, HotY; public nint Mask, Color; }

        [DllImport("user32.dll")]
        private static extern nint CreateIconIndirect(ref IconInfo info);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(nint icon);

        [DllImport("gdi32.dll")]
        private static extern nint CreateBitmap(int width, int height, uint planes, uint bits, byte[] data);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(nint handle);

        /// <summary>Windows' three kinds of pointer read from their handles, for
        /// a PC where the capture does not bring the pointer: black and white
        /// with an inverting part, colors with a mask, and colors with an alpha
        /// of their own. Each comes out as Desktop Duplication would name it, so
        /// the drawing above fits all of them.</summary>
        [Fact]
        public void APointersShape_ComesFromItsHandle()
        {
            const int s = 32;
            static byte[] Rows(int rows, params byte[] row) => Enumerable.Repeat(row, rows).SelectMany(r => r).ToArray();
            static uint[] Stripes(params uint[] four) => Enumerable.Range(0, s * s).Select(i => four[i % s / 8]).ToArray();
            static (int Type, int Width, int Height, int HotX, int HotY, uint[] Pixels) Read(int maskHeight, byte[] mask, uint[] colors)
            {
                var info = new IconInfo { HotX = 4, HotY = 6, Mask = CreateBitmap(s, maskHeight, 1, 1, mask) };
                if (colors != null) info.Color = CreateBitmap(s, s, 1, 32, MemoryMarshal.AsBytes(colors.AsSpan()).ToArray());
                nint cursor = CreateIconIndirect(ref info);
                try
                {
                    var shape = CursorShape.Read(cursor).Value;
                    return (shape.Type, shape.Width, shape.Height, shape.HotX, shape.HotY, MemoryMarshal.Cast<byte, uint>(shape.Pixels).ToArray());
                }
                finally
                {
                    DestroyIcon(cursor);
                    DeleteObject(info.Mask);
                    if (info.Color != 0) DeleteObject(info.Color);
                }
            }
            static void Same((int, int, int, int, int, uint[] Pixels) got, int type, params uint[] four)
            {
                Assert.Equal((type, s, s, 4, 6), (got.Item1, got.Item2, got.Item3, got.Item4, got.Item5));
                Assert.Equal(Stripes(four), got.Pixels);
            }

            // Black, white, clear and inverting: the AND bits above the XOR bits.
            Same(Read(s * 2, [.. Rows(s, 0, 0, 0xFF, 0xFF), .. Rows(s, 0, 0xFF, 0, 0xFF)], null), CursorShape.Masked, 0, 0xFFFFFF, 0xFF000000, 0xFFFFFFFF);
            // Two colors that cover, clear, and one that inverts.
            Same(Read(s, Rows(s, 0, 0, 0xFF, 0xFF), Stripes(0xFF8000, 0x102030, 0, 0xFFFFFF)), CursorShape.Masked, 0xFF8000, 0x102030, 0xFF000000, 0xFFFFFFFF);
            uint[] own = [0xFFFFFFFF, 0x80800000, 0x40000040, 0];
            Same(Read(s, Rows(s, 0, 0, 0xFF, 0xFF), Stripes(own)), CursorShape.Color, own);
            Assert.Null(CursorShape.Read(0));
        }

        /// <summary>The tip stays where it is when the pointer grows, and a
        /// white one has no dark edge over white.</summary>
        [Fact]
        public void ALargerPointer_StaysInPlace_WithACleanEdge()
        {
            const int s = 32, w = 400, h = 200;
            var (x, y, width, _) = PictureWork.PointerPlace(100, 50, 7, 3, s, s, 0.675f, 4);
            Assert.Equal(107 * 0.675, x + 7 * 0.675 * 4, 0.001);
            Assert.Equal(53 * 0.675, y + 3 * 0.675 * 4, 0.001);
            Assert.Equal(s * 0.675 * 4, width, 0.001);

            var half = Enumerable.Range(0, s * s).Select(i => i % s < 16 ? 0xFFFFFFFF : 0).ToArray();
            var (colors, invert, _, _) = PictureWork.Split(2, s, s, s * 4, MemoryMarshal.AsBytes(half.AsSpan()));
            Assert.Null(invert);
            using var card = new Card();
            nint target = card.Texture(w, h, Enumerable.Repeat(0xFFFFFFFF, w * h).ToArray());
            card.Work.Pointer(card.Texture(s, s, colors), 0, target, w, h, (50, 20, s * 5, s * 5));
            Assert.All(card.Read(target, w, h), pixel => Assert.Equal(0xFFFFFFFF, pixel));
        }

        /// <summary>The small picture for the lighting, which the card makes in
        /// one turn and a later one takes: the same as one that is waited for,
        /// and turned upright.</summary>
        [Fact]
        public void TheLightingsPicture_NeedsNoWait()
        {
            const int w = 256, h = 128;
            using var card = new Card();
            nint picture = card.Texture(w, h, Enumerable.Range(0, w * h).Select(i => i % w < w / 2 ? 0xFFFF0000 : i / w < h / 2 ? 0xFF00FF00 : 0xFF0000FF).ToArray());
            using ScreenDownscaler waited = card.Downscaler(), later = card.Downscaler();
            var right = waited.Read(picture, 2, 0);
            Assert.Equal((32, 64), (right.Cols, right.Rows));
            Assert.Equal(new[] { 0xFF0000, 0xFF0000, 0x0000FF, 0x00FF00 }, new[] { right.Cells[0], right.Cells[31], right.Cells[63 * 32], right.Cells[63 * 32 + 31] });
            Assert.True(later.Start(picture));
            ScreenFrame made = null;
            Assert.True(SpinWait.SpinUntil(() => (made = later.Finish(2, 0, wait: false)) != null, TimeSpan.FromSeconds(20)));
            Assert.Equal(right.Cells, made.Cells);
        }

        /// <summary>Ten colors in the encoder's format are what BT.709 says, in
        /// the limited range the stream names.</summary>
        [Fact]
        public void TheEncodersPicture_HasTheRightColors()
        {
            uint[] colors = [0x000000, 0xFFFFFF, 0x808080, 0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0xFF8000, 0xE0AC69, 0x0D6E78];
            const int size = 32;
            int w = size * colors.Length;
            using var card = new Card();
            nint planes = card.Texture(w, size, format: StreamGpu.FormatNv12);
            card.Work.ToNv12(card.Texture(w, size, Enumerable.Range(0, w * size).Select(i => 0xFF000000 | colors[i % w / size]).ToArray()), planes, w, size);
            byte[] got = card.ReadPlanes(planes, w, size);
            for (int i = 0; i < colors.Length; i++)
            {
                double r = (colors[i] >> 16) / 255.0, g = (colors[i] >> 8 & 0xFF) / 255.0, b = (colors[i] & 0xFF) / 255.0, y = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                int x = i * size + size / 2, at = size * w + size / 4 * w + x;
                Assert.Equal(16 + 219 * y, got[size / 2 * w + x], 1.0);
                Assert.Equal(128 + 224 * (b - y) / 1.8556, got[at], 1.0);
                Assert.Equal(128 + 224 * (r - y) / 1.5748, got[at + 1], 1.0);
            }
        }

        /// <summary>A device whose driver ends it when the test says so. It is on
        /// the same graphics card as another one, or on the card of that number. It
        /// is a COM object with nothing in it but the count of its holders and
        /// ID3D11Device::GetDeviceRemovedReason.</summary>
        internal sealed class LostCard : IDisposable
        {
            private const int Slot = 39;

            private delegate int Reason(nint device);
            private delegate uint Counts(nint device);

            private readonly nint _device = Marshal.AllocHGlobal((Slot + 2) * nint.Size);
            private readonly Reason _reason;
            private readonly Counts _more, _less;

            public readonly StreamGpu Gpu = (StreamGpu)RuntimeHelpers.GetUninitializedObject(typeof(StreamGpu));
            /// <summary>How many hold it. The test itself is one.</summary>
            public int Held = 1;
            public bool Lost;
            /// <summary>Why, once it is lost. DXGI_ERROR_DEVICE_REMOVED is the
            /// reason when the driver is updated.</summary>
            public int By = unchecked((int)0x887A0005);
            /// <summary>What its graphics card is.</summary>
            public (uint Maker, uint Model, Version Driver) Card { set => Make(Gpu, value); }

            public LostCard(StreamGpu beside, long? luid = null)
            {
                _reason = _ => Lost ? By : 0;
                _more = _ => (uint)++Held;
                _less = _ => (uint)--Held;
                Marshal.WriteIntPtr(_device, _device + nint.Size);
                foreach (var (slot, call) in new (int, Delegate)[] { (1, _more), (2, _less), (Slot, _reason) })
                    Marshal.WriteIntPtr(_device + (slot + 1) * nint.Size, Marshal.GetFunctionPointerForDelegate(call));
                foreach (var field in typeof(StreamGpu).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
                    if (field.Name == "_device") field.SetValue(Gpu, _device);
                    else if (field.Name.Contains(nameof(StreamGpu.Luid))) field.SetValue(Gpu, luid ?? beside.Luid);
            }

            public void Dispose() => Marshal.FreeHGlobal(_device);
        }

        /// <summary>Has a device say that it is on such a card.</summary>
        internal static void Make(StreamGpu gpu, (uint Maker, uint Model, Version Driver) card)
            => typeof(StreamGpu).GetField("<Card>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(gpu, card);

        /// <summary>The drawing on Windows' software renderer, and its textures
        /// read back.</summary>
        internal sealed class Card : IDisposable
        {
            private readonly List<nint> _made = new();
            public readonly StreamGpu Gpu = Renderer();
            public readonly PictureWork Work;

            public Card() => Work = new PictureWork(Gpu.Device, Gpu.Context);

            /// <summary>A device on that renderer.</summary>
            public static StreamGpu Renderer()
            {
                var factory4 = new Guid("1bc6ea02-ef36-464f-bf0c-21ca39e5168a");
                var adapter1 = new Guid("29038f61-3839-4626-91fd-086879011a05");
                Assert.Equal(0, CreateDXGIFactory1(in factory4, out nint factory));
                Assert.Equal(0, Call<Find>(factory, 27)(factory, in adapter1, out nint adapter)); // IDXGIFactory4::EnumWarpAdapter
                var gpu = new StreamGpu(adapter);
                Marshal.Release(adapter);
                Marshal.Release(factory);
                return gpu;
            }

            public ScreenDownscaler Downscaler() => new(Gpu.Device, Gpu.Context);

            public nint Texture(int width, int height, uint[] pixels = null, uint format = ScreenDxgi.FORMAT_B8G8R8A8_UNORM)
            {
                nint made = Gpu.Texture(width, height, format, StreamGpu.ShaderDraws | (format == StreamGpu.FormatNv12 ? 0 : StreamGpu.ShaderReads), pixels: pixels);
                _made.Add(made);
                return made;
            }

            public uint[] Read(nint texture, int width, int height)
                => MemoryMarshal.Cast<byte, uint>(Read(texture, width, height, ScreenDxgi.FORMAT_B8G8R8A8_UNORM, width * 4, height)).ToArray();

            /// <summary>NV12: a byte of brightness for each pixel, then two of
            /// color for each four.</summary>
            public byte[] ReadPlanes(nint texture, int width, int height) => Read(texture, width, height, StreamGpu.FormatNv12, width, height * 3 / 2);

            private byte[] Read(nint texture, int width, int height, uint format, int row, int rows)
            {
                const uint Staging = 3, ProcessorReads = 0x20000;
                nint staging = Gpu.Texture(width, height, format, 0, usage: Staging, access: ProcessorReads);
                Gpu.Copy(texture, staging);
                Assert.Equal(0, Gpu.Map(staging, StreamGpu.MapRead, 0, out var mapped));
                var bytes = new byte[row * rows];
                for (int y = 0; y < rows; y++) mapped.Row(y, row).CopyTo(bytes.AsSpan(y * row));
                Gpu.Unmap(staging);
                Marshal.Release(staging);
                return bytes;
            }

            public void Dispose()
            {
                Work.Dispose();
                foreach (nint made in _made) Marshal.Release(made);
                Gpu.Dispose();
            }

            private delegate int Find(nint self, in Guid iid, out nint found);

            private static T Call<T>(nint com, int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(ScreenDxgi.Slot(com, slot));

            [DllImport("dxgi.dll")]
            private static extern int CreateDXGIFactory1(in Guid iid, out nint factory);
        }
    }
}
