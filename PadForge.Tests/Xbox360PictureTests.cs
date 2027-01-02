using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Common.Shells;
using PadForge.Models2D;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The 2D picture of the Xbox 360 Controller, which
    /// tools/xbox_360_art.py draws from the meshes of its 3D model. What it
    /// has on both sides is mirrored, a control lights where it is drawn, the
    /// sticks stand over empty wells, and what shows at rest takes the colors
    /// of another design.</summary>
    public class Xbox360PictureTests
    {
        private const int Width = Xbox360Layout.BaseWidth;
        private const int Height = Xbox360Layout.BaseHeight;

        private static OverlayElement The(string target)
            => Assert.Single(Xbox360Layout.Overlays, o => o.TargetName == target);

        /// <summary>A picture's pixels, four bytes each with the alpha
        /// last.</summary>
        private static byte[] Pixels(BitmapSource picture, double wide, double high)
        {
            Assert.NotNull(picture);
            var art = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
            Assert.Equal((wide, high), ((double)art.PixelWidth, (double)art.PixelHeight));
            var pixels = new byte[art.PixelWidth * art.PixelHeight * 4];
            art.CopyPixels(pixels, art.PixelWidth * 4, 0);
            return pixels;
        }

        private static byte[] Load(string file, double wide, double high)
            => Pixels(EmbeddedBitmaps.Load("2DModels/XBOX360/" + file), wide, high);

        /// <summary>A control's own picture. It is drawn for its place, one
        /// pixel to one.</summary>
        private static byte[] Load(OverlayElement ov) => Load(ov.ImageFile, ov.Width, ov.Height);

        private static byte[] Base() => Load("XB360_base.png", Width, Height);

        /// <summary>The triggers at rest carry their own names, so those two
        /// are alike in their outline alone.</summary>
        [Theory]
        [InlineData("LeftTrigger", "RightTrigger", false)]
        [InlineData("LeftTriggerBase", "RightTriggerBase", true)]
        [InlineData("LeftShoulder", "RightShoulder", false)]
        public void TheTwoSidesAreMirrors(string left, string right, bool named)
        {
            var (l, r) = (The(left), The(right));
            Assert.Equal((Width - l.X - l.Width, l.Y, l.Width, l.Height), (r.X, r.Y, r.Width, r.Height));
            var (a, b, wide) = (Load(l), Load(r), (int)l.Width);
            for (int i = 0; i < a.Length / 4; i++)
                for (int c = named ? 3 : 0; c < 4; c++)
                    Assert.True(a[i * 4 + c] == b[(i / wide * wide + wide - 1 - i % wide) * 4 + c],
                        $"{left} and {right} differ at {i % wide}, {i / wide}");
        }

        /// <summary>The picture at rest, the triggers behind the body
        /// included, draws everything that can light, so no light comes up
        /// beside its control or on the empty ground.</summary>
        [Fact]
        public void EveryControlLightsWhereItIsDrawn()
        {
            var rest = Base();
            int At(OverlayElement ov, int i) => (((int)ov.Y + i / (int)ov.Width) * Width + (int)ov.X + i % (int)ov.Width) * 4 + 3;
            foreach (var ov in Xbox360Layout.Overlays.Where(o => o.ElementType == OverlayElementType.TriggerBase))
            {
                var art = Load(ov);
                for (int i = 0; i < art.Length / 4; i++)
                    if (art[i * 4 + 3] > 128) rest[At(ov, i)] = 255;
            }
            foreach (var ov in Xbox360Layout.Overlays)
            {
                var art = Load(ov);
                int off = Enumerable.Range(0, art.Length / 4).Count(i => art[i * 4 + 3] > 128 && rest[At(ov, i)] <= 128);
                Assert.True(off == 0, $"{ov.TargetName} lights {off} pixels beside the controller");
            }
        }

        /// <summary>The sticks are pictures of their own, because they move.
        /// Under each lies its well, with the dark stem of the stick in the
        /// middle and no second stick.</summary>
        [Theory]
        [InlineData("LeftThumbRing")]
        [InlineData("RightThumbRing")]
        public void AStickStandsOverItsEmptyWell(string target)
        {
            var ov = The(target);
            var stick = Load(ov);
            int middle = ((int)ov.Height / 2 * (int)ov.Width + (int)ov.Width / 2) * 4;
            Assert.Equal(255, stick[middle + 3]);
            Assert.InRange(stick[middle + 1], 90, 125);
            Assert.InRange(Base()[((int)(ov.Y + ov.Height / 2) * Width + (int)(ov.X + ov.Width / 2)) * 4 + 1], 25, 60);
        }

        /// <summary>In the pink design the shell, a trigger and a stick take
        /// its colors, and the A button keeps its green.</summary>
        [Fact]
        public void ADesignColorsWhatShowsAtRest()
        {
            byte[] In(string file, double wide, double high) => Pixels(FlatPicture.Of("XBOX360", file, "XBOX360", "Pink"), wide, high);
            var (white, pink) = (Base(), In("XB360_base.png", Width, Height));
            int shell = (900 * Width + Width / 2) * 4;
            Assert.InRange(white[shell + 2] - white[shell + 1], -3, 3);
            Assert.InRange(pink[shell + 2] - pink[shell + 1], 30, 70);

            var a = The("ButtonA");
            int floor = (((int)a.Y + 20) * Width + (int)a.X + (int)a.Width / 2) * 4;
            for (int c = 0; c < 4; c++) Assert.InRange(pink[floor + c] - white[floor + c], -2, 2);

            var trigger = The("LeftTriggerBase");
            int upper = (12 * (int)trigger.Width + (int)trigger.Width / 2) * 4;
            var colored = In(trigger.ImageFile, trigger.Width, trigger.Height);
            Assert.InRange(colored[upper + 2] - colored[upper + 1], 30, 70);
            Assert.Equal(Load(trigger)[upper + 3], colored[upper + 3]);

            var stick = The("LeftThumbRing");
            Assert.NotNull(FlatPicture.Of("XBOX360", stick.ImageFile, "XBOX360", "Pink"));
        }
    }
}
