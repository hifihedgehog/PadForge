using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Models2D;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The 2D picture of the first Switch Pro Controller, which
    /// tools/switch_pro_art.py draws from the meshes of its 3D model. What it
    /// has on both sides is mirrored, a control lights where it is drawn, and
    /// the sticks stand over empty wells.</summary>
    public class SwitchProPictureTests
    {
        private const int Width = SwitchProLayout.BaseWidth;
        private const int Height = SwitchProLayout.BaseHeight;

        private static OverlayElement The(string target)
            => Assert.Single(SwitchProLayout.Overlays, o => o.TargetName == target);

        /// <summary>A picture's pixels, four bytes each with the alpha
        /// last.</summary>
        private static byte[] Load(string path, double wide, double high)
        {
            var art = new FormatConvertedBitmap(EmbeddedBitmaps.Load(path), PixelFormats.Bgra32, null, 0);
            Assert.Equal((wide, high), ((double)art.PixelWidth, (double)art.PixelHeight));
            var pixels = new byte[art.PixelWidth * art.PixelHeight * 4];
            art.CopyPixels(pixels, art.PixelWidth * 4, 0);
            return pixels;
        }

        /// <summary>A control's own picture. It is drawn for its place, one
        /// pixel to one.</summary>
        private static byte[] Load(OverlayElement ov) => Load("2DModels/SWITCHPRO/" + ov.ImageFile, ov.Width, ov.Height);

        private static byte[] Base() => Load(SwitchProLayout.BasePath, Width, Height);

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
            foreach (var ov in SwitchProLayout.Overlays.Where(o => o.ElementType == OverlayElementType.TriggerBase))
            {
                var art = Load(ov);
                for (int i = 0; i < art.Length / 4; i++)
                    if (art[i * 4 + 3] > 128) rest[At(ov, i)] = 255;
            }
            foreach (var ov in SwitchProLayout.Overlays)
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
            Assert.InRange(stick[middle + 1], 70, 90);
            Assert.InRange(Base()[((int)(ov.Y + ov.Height / 2) * Width + (int)(ov.X + ov.Width / 2)) * 4 + 1], 30, 50);
        }
    }
}
