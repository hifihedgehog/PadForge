using System.Linq;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Watch;
using MediaClock = PadForge.Engine.RemotePlay.Media.MediaClock;

namespace PadForge.Tests
{
    /// <summary>
    /// When this PC is slower than the stream, and what it takes instead. The
    /// seconds are those of <see cref="RemotePlayPageTests"/>, because the page
    /// in a browser has the same rule.
    /// </summary>
    public class RemotePlayWatchLoadTests
    {
        /// <summary>A stream whose picture has that size, with the counts that a
        /// player has of it.</summary>
        private sealed class Stream(int width, int height)
        {
            private WatchLoad _load;
            private long _now, _came, _lost, _decoded, _late;

            /// <summary>One more second. The player looks ten times in
            /// it.</summary>
            /// <param name="lost">Packets that the network lost.</param>
            /// <param name="late">How often the pictures that waited were thrown
            /// away.</param>
            public WatchRoom? Second(int came, int decoded, int lost = 0, int late = 0)
            {
                WatchRoom? less = null;
                (_lost, _late) = (_lost + lost, _late + late);
                for (int i = 0; i < 10; i++)
                {
                    _now += MediaClock.Second / 10;
                    _came += came * (i + 1) / 10 - came * i / 10;
                    _decoded += decoded * (i + 1) / 10 - decoded * i / 10;
                    less = _load.Look(_now, new LinkWatchNumbers(0, 0, 0, _came, _lost, 0, 0), _decoded, _late, (width, height)) ?? less;
                }
                return less;
            }
        }

        /// <summary>Sixty pictures come each second, and fifty of them are
        /// decoded. A new picture has three seconds to start. After three slow
        /// seconds this PC takes the next smaller one, in the same shape. The
        /// next step has the same time. Below 540 lines there is none.</summary>
        [Theory]
        [InlineData(7680, 4320, 5120, 2880)]
        [InlineData(5120, 2880, 3840, 2160)]
        [InlineData(3840, 2160, 2560, 1440)]
        [InlineData(2560, 1440, 1920, 1080)]
        [InlineData(1920, 1080, 1280, 720)]
        [InlineData(1728, 1080, 1152, 720)]
        [InlineData(1280, 720, 960, 540)]
        [InlineData(3440, 1440, 2580, 1080)]
        [InlineData(1080, 1920, 720, 1280)]
        [InlineData(960, 540, 0, 0)]
        [InlineData(640, 360, 0, 0)]
        public void APcThatIsTooSlow_TakesTheNextSmallerPicture(int width, int height, int lessWidth, int lessHeight)
        {
            var stream = new Stream(width, height);
            WatchRoom? less = lessWidth == 0 ? null : WatchRoom.All with { Width = lessWidth, Height = lessHeight };
            Assert.All(Enumerable.Range(0, 6), _ => Assert.Null(stream.Second(60, 50)));
            Assert.Equal(less, stream.Second(60, 50));
            Assert.All(Enumerable.Range(0, 5), _ => Assert.Null(stream.Second(60, 50)));
            Assert.Equal(less, stream.Second(60, 50));
        }

        /// <summary>At more than 60 pictures a second this PC first takes 60, of
        /// the same size.</summary>
        [Fact]
        public void ATooFastStream_ComesSlowerFirst()
        {
            var stream = new Stream(1920, 1080);
            Assert.All(Enumerable.Range(0, 6), _ => Assert.Null(stream.Second(110, 90)));
            Assert.Equal(WatchRoom.All with { Rate = 60 }, stream.Second(110, 90));
            Assert.All(Enumerable.Range(0, 5), _ => Assert.Null(stream.Second(60, 50)));
            Assert.Equal(WatchRoom.All with { Width = 1280, Height = 720 }, stream.Second(60, 50));
        }

        /// <summary>Of a stream with more than 120 pictures a second this PC first
        /// takes 120. What follows is as for a display of 120.</summary>
        [Theory]
        [InlineData(240, 180)]
        [InlineData(144, 130)]
        public void AVeryFastStream_ComesAt120First(int came, int decoded)
        {
            var stream = new Stream(1920, 1080);
            Assert.All(Enumerable.Range(0, 6), _ => Assert.Null(stream.Second(came, decoded)));
            Assert.Equal(WatchRoom.All with { Rate = 120 }, stream.Second(came, decoded));
            Assert.All(Enumerable.Range(0, 5), _ => Assert.Null(stream.Second(120, 100)));
            Assert.Equal(WatchRoom.All with { Rate = 60 }, stream.Second(120, 100));
            Assert.All(Enumerable.Range(0, 5), _ => Assert.Null(stream.Second(60, 50)));
            Assert.Equal(WatchRoom.All with { Width = 1280, Height = 720 }, stream.Second(60, 50));
        }

        /// <summary>A PC that takes a tenth of a second for a picture throws all
        /// away that waited, again and again. What comes until the next key frame
        /// reaches no decoder and counts for nothing, so few come. It is too slow
        /// all the same.</summary>
        [Fact]
        public void PicturesThatAreThrownAway_CountAsWell()
        {
            var stream = new Stream(1920, 1080);
            Assert.All(Enumerable.Range(0, 6), _ => Assert.Null(stream.Second(19, 9, late: 1)));
            Assert.Equal(WatchRoom.All with { Width = 1280, Height = 720 }, stream.Second(19, 9, late: 1));
        }

        /// <summary>A PC that keeps up keeps its picture. One or two pictures may
        /// still be in its decoder, what the network lost is not its fault, a
        /// still screen says nothing, and a hitch passes.</summary>
        [Theory]
        [InlineData("60 58 0 0")]
        [InlineData("60 57 0 0")]
        [InlineData("60 40 2 0")]
        [InlineData("60 40 2 1")]
        [InlineData("15 5 0 0")]
        [InlineData("60 40 0 0, 60 40 0 1, 60 70 0 0")]
        public void APcThatKeepsUp_KeepsItsPicture(string seconds)
        {
            var stream = new Stream(1920, 1080);
            for (int i = 0; i < 10; i++)
                foreach (var s in seconds.Split(", ").Select(s => s.Split(' ').Select(int.Parse).ToArray())) Assert.Null(stream.Second(s[0], s[1], s[2], s[3]));
        }

        /// <summary>What a PC that did not keep up says of a codec: no larger and no
        /// quicker pictures than it takes now. The entry stands for pictures that lie
        /// and for pictures that stand, so it is turned to the one that was too much.
        /// A card that takes its size only as it is has no such choice.</summary>
        /// <param name="room">Width, height and rate, 0 for no end.</param>
        [Theory]
        [InlineData("16384 16384 0", false, "0 0 0", "16384 16384 0")]
        [InlineData("16384 16384 0", false, "5120 2880 0", "5120 2880 0")]
        [InlineData("4096 2304 0", false, "5120 2880 0", "4096 2304 0")]
        [InlineData("4096 2304 0", false, "1080 1920 0", "1080 1920 0")]
        [InlineData("4096 2304 0", false, "2580 1440 0", "2580 1440 0")]
        [InlineData("2304 1080 0", false, "1440 2560 0", "1080 2304 0")]
        [InlineData("2304 1080 0", true, "1440 2560 0", "1440 1080 0")]
        [InlineData("8192 8192 0", false, "0 0 60", "8192 8192 60")]
        [InlineData("8192 8192 240", false, "0 0 120", "8192 8192 120")]
        [InlineData("8192 8192 30", false, "0 0 60", "8192 8192 30")]
        public void ACodec_IsHeldToWhatThisPcTakes(string codec, bool asIs, string room, string held)
        {
            static int[] Of(string numbers) => numbers.Split(' ').Select(int.Parse).ToArray();
            static LinkCodec Codec(int[] n, bool asIs) => new(PictureCodec.Hevc, n[0], n[1]) { Rate = n[2], AsIs = asIs };
            int[] most = Of(room);
            var takes = new WatchRoom(most[0] > 0 ? most[0] : int.MaxValue, most[1] > 0 ? most[1] : int.MaxValue, most[2] > 0 ? most[2] : double.MaxValue);
            Assert.Equal(Codec(Of(held), asIs), takes.Hold(Codec(Of(codec), asIs)));
        }
    }
}
