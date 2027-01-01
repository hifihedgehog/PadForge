using PadForge.Engine.RemotePlay.Link;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The lists for a picture that is set up by hand.</summary>
    public class PictureChoicesTests
    {
        [Fact]
        public void TheLines_EndAtThePcsDisplay()
        {
            Assert.Equal([240, 360, 480, 540, 720, 800, 900, 1080], PictureChoices.Lines(1080, 0));
            Assert.Equal([240, 360, 480, 540, 720, 768], PictureChoices.Lines(768, 0));
            Assert.Equal(4320, PictureChoices.Lines(0, 0)[^1]);
        }

        [Fact]
        public void TheFrames_EndAtWhatThePcsDisplayShows()
        {
            Assert.Equal([10, 15, 24, 30, 45, 60], PictureChoices.Frames(60, 144, 0));
            Assert.Equal([10, 15, 24, 30, 45, 60, 75, 90, 100], PictureChoices.Frames(100, 144, 0));
        }

        /// <summary>A phone shows each picture sooner when more of them come, also
        /// when its own screen does not show all of them.</summary>
        [Theory]
        [InlineData(0)]
        [InlineData(60)]
        public void AScreenOfSixty_GetsOneHundredAndTwentyToo(int viewer) => Assert.Equal(120, PictureChoices.Frames(240, viewer, 0)[^1]);

        [Fact]
        public void AFasterScreen_GetsItsOwn()
        {
            Assert.Equal(240, PictureChoices.Frames(360, 240, 0)[^1]);
            Assert.Equal([120, 144, 165, 170], PictureChoices.Frames(0, 170, 0)[^4..]);
        }

        [Fact]
        public void WhatIsPicked_StaysInItsList()
        {
            Assert.Equal([240, 360, 480, 540, 720, 2160], PictureChoices.Lines(720, 2160));
            Assert.Equal([10, 15, 24, 30, 45, 50, 60], PictureChoices.Frames(60, 60, 50));
            Assert.Equal([45, 60, 240], PictureChoices.Frames(60, 60, 240)[^3..]);
            Assert.Equal(900_000, PictureChoices.Kbit(900_000)[^1]);
            Assert.Equal(PictureChoices.Kbit(0), PictureChoices.Kbit(300));
        }
    }
}
