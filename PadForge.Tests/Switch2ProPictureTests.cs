using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Models2D;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The 2D picture of the Switch 2 Pro Controller, which
    /// tools/switch_2_pro_art.py draws from the meshes of its 3D model. What
    /// it has on both sides is mirrored, a control lights where it is drawn,
    /// the sticks stand over empty wells, and the rear buttons stand clear of
    /// the body.</summary>
    public class Switch2ProPictureTests
    {
        private const int Width = Switch2ProLayout.BaseWidth;
        private const int Height = Switch2ProLayout.BaseHeight;

        private static OverlayElement The(string target)
            => Assert.Single(Switch2ProLayout.Overlays, o => o.TargetName == target);

        /// <summary>A picture's pixels, four bytes each with the alpha last,
        /// and how wide and high it is.</summary>
        private static (byte[] Pixels, int Wide, int High) Load(string path)
        {
            var bmp = EmbeddedBitmaps.Load(path);
            Assert.NotNull(bmp);
            var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
            var px = new byte[conv.PixelWidth * conv.PixelHeight * 4];
            conv.CopyPixels(px, conv.PixelWidth * 4, 0);
            return (px, conv.PixelWidth, conv.PixelHeight);
        }

        /// <summary>A control's own picture. It is drawn for its place, one
        /// pixel to one.</summary>
        private static (byte[] Pixels, int Wide, int High) Load(OverlayElement ov)
        {
            var art = Load("2DModels/SWITCH2PRO/" + ov.ImageFile);
            Assert.Equal((ov.Width, ov.Height), (art.Wide, art.High));
            return art;
        }

        private static byte[] Base()
        {
            var (px, wide, high) = Load(Switch2ProLayout.BasePath);
            Assert.Equal((Width, Height), (wide, high));
            return px;
        }

        [Theory]
        [InlineData("LeftTrigger", "RightTrigger")]
        [InlineData("LeftTriggerBase", "RightTriggerBase")]
        [InlineData("LeftShoulder", "RightShoulder")]
        [InlineData("LeftPaddle", "RightPaddle")]
        public void TheTwoSidesAreMirrors(string left, string right)
        {
            var (l, r) = (The(left), The(right));
            Assert.Equal((Width - l.X - l.Width, l.Y, l.Width, l.Height), (r.X, r.Y, r.Width, r.Height));
            var (a, wide, high) = Load(l);
            var (b, _, _) = Load(r);
            for (int y = 0; y < high; y++)
                for (int x = 0; x < wide; x++)
                    for (int c = 0; c < 4; c++)
                        Assert.True(a[(y * wide + x) * 4 + c] == b[(y * wide + wide - 1 - x) * 4 + c],
                            $"{left} and {right} differ at {x}, {y}");
        }

        /// <summary>The picture at rest, the triggers behind the body
        /// included, draws everything that can light, so no light comes up
        /// beside its control or on the empty ground.</summary>
        [Fact]
        public void EveryControlLightsWhereItIsDrawn()
        {
            var rest = Base();
            bool Drawn(int x, int y) => rest[(y * Width + x) * 4 + 3] > 128;
            foreach (var ov in Switch2ProLayout.Overlays.Where(o => o.ElementType == OverlayElementType.TriggerBase))
            {
                var (art, wide, high) = Load(ov);
                for (int y = 0; y < high; y++)
                    for (int x = 0; x < wide; x++)
                        if (art[(y * wide + x) * 4 + 3] > 128) rest[(((int)ov.Y + y) * Width + (int)ov.X + x) * 4 + 3] = 255;
            }
            foreach (var ov in Switch2ProLayout.Overlays)
            {
                var (art, wide, high) = Load(ov);
                int off = Enumerable.Range(0, wide * high)
                    .Count(i => art[i * 4 + 3] > 128 && !Drawn((int)ov.X + i % wide, (int)ov.Y + i / wide));
                Assert.True(off == 0, $"{ov.TargetName} lights {off} pixels beside the controller");
            }
        }

        /// <summary>The sticks are pictures of their own, because they move.
        /// Under each lies its well, with the light foot of the stick in the
        /// middle and no second stick.</summary>
        [Theory]
        [InlineData("LeftThumbRing")]
        [InlineData("RightThumbRing")]
        public void AStickStandsOverItsEmptyWell(string target)
        {
            var ov = The(target);
            var (stick, wide, high) = Load(ov);
            int middle = (high / 2 * wide + wide / 2) * 4;
            Assert.Equal(255, stick[middle + 3]);
            Assert.InRange(stick[middle + 1], 0, 60);
            Assert.InRange(Base()[((int)(ov.Y + ov.Height / 2) * Width + (int)(ov.X + ov.Width / 2)) * 4 + 1], 150, 180);
        }

        /// <summary>GL and GR cannot be seen from the front, so they lie
        /// beside the grips, drawn at rest as well. There is empty ground
        /// between each and the body, where one would claim the clicks of
        /// whatever it covered.</summary>
        [Theory]
        [InlineData("LeftPaddle")]
        [InlineData("RightPaddle")]
        public void ARearButtonStandsClearOfTheBody(string target)
        {
            var ov = The(target);
            var rest = Base();
            bool Drawn(double x, double y) => rest[((int)y * Width + (int)x) * 4 + 3] > 0;
            Assert.True(Drawn(ov.X + ov.Width / 2, ov.Y + ov.Height / 2), target + " is not drawn at rest");

            int step = ov.X < Width / 2.0 ? 1 : -1;
            double edge = step > 0 ? ov.X + ov.Width : ov.X - 1;
            for (int y = (int)ov.Y; y < ov.Y + ov.Height; y++)
                for (int gap = 1; gap <= 10; gap++)
                    Assert.False(Drawn(edge + step * gap, y), $"something is drawn {gap} pixels beside {target} in row {y}");
        }
    }
}
