using System;
using PadForge.Common.TouchController;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The grip's size and place (#599), the one definition Arrange and the
    /// overlay's grip share: its size against the screen's shorter side with
    /// a least size for a finger, its own place at the top's middle, the
    /// place a pad keeps for it in the arrangement drawn, and its box kept on
    /// the screen.
    /// </summary>
    public sealed class PadGripMarkTests
    {
        private static void Near(double expected, double actual, double within = 1e-9)
            => Assert.True(Math.Abs(expected - actual) <= within, $"expected {expected}, got {actual}");

        [Theory]
        [InlineData(1920, 1080)]
        [InlineData(1080, 1920)]
        [InlineData(3840, 2160)]
        public void ItsSize_IsKeptAgainstTheScreensShorterSide(double width, double height)
        {
            var (w, h) = PadGripMark.Size(width, height);
            double unit = Math.Min(width, height) / PadPlacement.Short;
            Near(PadGripMark.WidthUnits * unit, w);
            Near(PadGripMark.HeightUnits * unit, h);
        }

        [Fact]
        public void OnASmallScreen_ItKeepsItsLeastSize_AndNeverMoreThanTheScreen()
        {
            var (w, h) = PadGripMark.Size(320, 240);
            Assert.Equal(PadGripMark.LeastWidthPixels, w);
            Assert.Equal(PadGripMark.LeastHeightPixels, h);
            var (tw, th) = PadGripMark.Size(30, 10);
            Assert.Equal(30.0, tw);
            Assert.Equal(10.0, th);
            Assert.Equal((0.0, 0.0), PadGripMark.Size(0, -5));
        }

        [Fact]
        public void ItsOwnPlace_IsTheTopsMiddle_OneUnitDown()
        {
            var place = PadGripMark.Default(1920, 1080);
            Near(0.5, place.X);
            var box = PadGripMark.Rect(place, 1920, 1080);
            Near(1080 / PadPlacement.Short * PadGripMark.TopUnits, box.Y);
            Near(960, box.X + box.W / 2);
            Assert.Equal(new PadGripPlace(0.5, 0), PadGripMark.Default(0, 1080));
        }

        [Fact]
        public void ThePlaceDrawn_IsThePadsForThatArrangement_OrItsOwn()
        {
            var pad = new FitPad();
            pad.Faces[PadPlacement.Sideways] = 16.0 / 9;
            pad.Faces[PadPlacement.Upright] = 9.0 / 16;
            pad.Grip[PadPlacement.Upright] = new PadGripPlace(0.25, 0.75);
            Assert.Equal(new PadGripPlace(0.25, 0.75), PadGripMark.Of(pad, PadPlacement.Upright, 1080, 1920));
            Assert.Equal(PadGripMark.Default(1920, 1080), PadGripMark.Of(pad, PadPlacement.Sideways, 1920, 1080));
            Assert.Equal(PadGripMark.Default(1920, 1080), PadGripMark.Of(null, PadPlacement.Sideways, 1920, 1080));
            Assert.Equal(PadGripMark.Default(1920, 1080), PadGripMark.Of(pad, 7, 1920, 1080));
        }

        [Fact]
        public void ItsBox_StaysOnTheScreen_AndItsMiddleReadsBack()
        {
            var (w, h) = PadGripMark.Size(1920, 1080);
            var corner = PadGripMark.Rect(new PadGripPlace(-3, 9), 1920, 1080);
            Assert.Equal(0.0, corner.X);
            Near(1080 - h, corner.Y);
            var broken = PadGripMark.Rect(new PadGripPlace(double.NaN, double.PositiveInfinity), 1920, 1080);
            Near(960 - w / 2, broken.X);
            Assert.Equal(0.0, broken.Y);
            var place = new PadGripPlace(0.3, 0.6);
            var back = PadGripMark.MiddleOf(PadGripMark.Rect(place, 1920, 1080), 1920, 1080);
            Near(place.X, back.X);
            Near(place.Y, back.Y);
        }
    }
}
