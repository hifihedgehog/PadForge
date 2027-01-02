using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Models2D;
using PadForge.Services;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The DualSense Edge's own 2D art, which tools/dualsense_edge_art.py
    /// draws from the meshes of its 3D model. Its two Fn buttons stand below
    /// the sticks, where they are, and the two back buttons beside the grips
    /// in the outline they have from behind.
    ///
    /// The set is SEPARATE from the plain DualSense's for the same reason
    /// SWITCH2PRO is separate from SWITCHPRO: a pad must never render
    /// controls it has no wire for.
    /// </summary>
    public class DualSenseEdgeLayoutTests
    {
        private static readonly string[] EdgeExtras =
            { "LeftPaddle", "RightPaddle", "LeftFunction", "RightFunction" };

        [Fact]
        public void EdgeLayout_CarriesAllFourExtras()
        {
            var targets = DualSenseEdgeLayout.Overlays.Select(o => o.TargetName).ToList();
            foreach (var e in EdgeExtras)
                Assert.Single(targets, t => t == e);
        }

        /// <summary>The plain DualSense must not gain them. This is the
        /// assertion that fails if the two sets are ever merged.</summary>
        [Fact]
        public void PlainDualSenseLayout_CarriesNoneOfThem()
        {
            var targets = DualSenseLayout.Overlays.Select(o => o.TargetName).ToList();
            foreach (var e in EdgeExtras)
                Assert.DoesNotContain(e, targets);
        }

        /// <summary>Edge profiles resolve to the Edge set, and every other
        /// DualSense profile to the plain one.</summary>
        [Theory]
        [InlineData("dualsense-edge", "DUALSENSEEDGE", "DualSenseEdge")]
        [InlineData("dualsense-edge-composite", "DUALSENSEEDGE", "DualSenseEdge")]
        [InlineData("dualsense", "DualSense", "DualSense")]
        [InlineData("dualsense-composite", "DualSense", "DualSense")]
        [InlineData("dualshock-4-v2", "DS4", "DS4")]
        [InlineData("dualshock-3", "DS3", "DS3")]
        public void AssetFolders_RouteEdgeToItsOwnSet(string profileId, string want2D, string want3D)
        {
            var (name2D, name3D) = HMaestroProfileCatalog.ResolveAssetFolders(
                profileId, VirtualControllerType.PlayStation);
            Assert.Equal(want2D, name2D);
            Assert.Equal(want3D, name3D);
        }

        private static OverlayElement Of(string target)
            => Assert.Single(DualSenseEdgeLayout.Overlays, o => o.TargetName == target);

        /// <summary>What a DualSense has, the Edge has too: every target of
        /// the plain layout, the resting triggers among them, which nothing
        /// draws when their rows are missing.</summary>
        [Fact]
        public void EveryPlainTarget_ExistsInTheEdgeLayout()
        {
            foreach (var plain in DualSenseLayout.Overlays)
                Assert.Equal(plain.ElementType, Of(plain.TargetName).ElementType);
        }

        /// <summary>A control on the right is the mirror image of its
        /// partner on the left.</summary>
        [Theory]
        [InlineData("Trigger")]
        [InlineData("TriggerBase")]
        [InlineData("Shoulder")]
        [InlineData("ThumbRing")]
        [InlineData("ThumbButton")]
        [InlineData("Paddle")]
        [InlineData("Function")]
        public void LeftAndRight_AreMirrorImages(string control)
        {
            OverlayElement left = Of("Left" + control), right = Of("Right" + control);
            Assert.Equal((DualSenseEdgeLayout.BaseWidth - left.X - left.Width, left.Y, left.Width, left.Height),
                         (right.X, right.Y, right.Width, right.Height));
        }

        /// <summary>Each Fn button stands centered below its stick, and each
        /// back button beside the controller, clear of everything on
        /// it.</summary>
        [Fact]
        public void TheExtraButtons_StandBelowTheSticksAndBesideTheGrips()
        {
            OverlayElement stick = Of("LeftThumbRing"), fn = Of("LeftFunction"), back = Of("LeftPaddle");
            Assert.InRange(fn.X + fn.Width / 2 - stick.X - stick.Width / 2, -2, 2);
            Assert.True(fn.Y > stick.Y + stick.Height, "the Fn button covers the stick");

            byte[] pixels = Pixels("DualSense_base.png", out int width, out int height);
            bool Empty(int x) => Enumerable.Range(0, height).All(y => pixels[(y * width + x) * 4 + 3] == 0);
            int edge = (int)(back.X + back.Width);
            Assert.True(Enumerable.Range(edge, 6).All(Empty), "the back button touches the controller");
            Assert.All(DualSenseEdgeLayout.Overlays.Where(o => !o.TargetName.EndsWith("Paddle")), o => Assert.True(o.X > edge, o.TargetName));
        }

        /// <summary>PadForge lays the light bar's color over the blue that
        /// the picture starts with, so the mask has to cover all of it and
        /// nothing else. The Lighting group and the page of the web
        /// controller both place it, at the same spot.</summary>
        [Fact]
        public void TheLightMask_CoversTheBlueOfThePicture()
        {
            var (file, left, top, wide, high) = Assert.Single(PadPage.LightbarArt.For("dualsenseedge").Strips);
            byte[] picture = Pixels("DualSense_base.png", out int width, out _), mask = Pixels(file, out int across, out int down);
            Assert.Equal((wide, high), (across, down));
            int blue = 0, missed = 0, lit = 0;
            for (int y = 0; y < picture.Length / 4 / width; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4, u = x - (int)left, v = y - (int)top;
                    byte cover = u < 0 || v < 0 || u >= across || v >= down ? (byte)0 : mask[(v * across + u) * 4 + 3];
                    if (cover > 127) lit++;
                    if (picture[i] < 220 || picture[i + 2] > 60) continue;
                    blue++;
                    if (cover < 250) missed++;
                }
            Assert.True(blue > 5000, $"the picture shows {blue} blue pixels");
            Assert.Equal(0, missed);
            Assert.InRange(lit, blue, blue * 1.25);

            object page = ((IDictionary)typeof(WebControllerServer).GetField("LightingDefs", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null))["dualsenseedge"];
            T Get<T>(string field) => (T)page.GetType().GetField(field).GetValue(page);
            Assert.Equal(("2DModels/DUALSENSEEDGE/" + file, left, top, wide, high),
                         Assert.Single(Get<(string, double, double, double, double)[]>("Lightbar")));
            // The middle lamp of the page lies over the one in the picture.
            int lamp = ((int)(Get<double>("PipY") + Get<double>("PipHeight") / 2) * width + (int)Get<double>("PipCenterX")) * 4;
            Assert.True(picture[lamp] > 200 && picture[lamp + 1] > 200 && picture[lamp + 2] > 200, "the page's lamps stand beside the picture's");
        }

        /// <summary>A picture of the folder, four bytes a pixel, blue
        /// first.</summary>
        private static byte[] Pixels(string file, out int width, out int height, [CallerFilePath] string me = null)
        {
            string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(me), "..", "PadForge.App", "2DModels", "DUALSENSEEDGE", file));
            var picture = new FormatConvertedBitmap(BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0],
                PixelFormats.Bgra32, null, 0);
            (width, height) = (picture.PixelWidth, picture.PixelHeight);
            var pixels = new byte[width * height * 4];
            picture.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }

        /// <summary>Every Edge overlay stays inside its canvas.</summary>
        [Fact]
        public void EveryOverlay_IsInBounds()
        {
            foreach (var o in DualSenseEdgeLayout.Overlays)
            {
                Assert.True(o.X >= 0 && o.Y >= 0,
                    $"{o.TargetName} at ({o.X},{o.Y})");
                Assert.True(o.X + o.Width <= DualSenseEdgeLayout.BaseWidth,
                    $"{o.TargetName} runs past the right edge");
                Assert.True(o.Y + o.Height <= DualSenseEdgeLayout.BaseHeight,
                    $"{o.TargetName} runs past the bottom edge");
            }
        }
    }
}
