using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Models2D;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The 2D picture of the 2015 Steam Controller, which
    /// tools/steam_controller_2015_art.py draws from the meshes of its 3D
    /// model. Its two sides are mirrors, a control lights where it is drawn,
    /// the stick stands over an empty well, and the grip buttons stand clear
    /// of the body. The four directions and the second stick, which the
    /// controller does not have, lie on its round trackpads.</summary>
    public class SteamController2015PictureTests
    {
        private const string Folder = "2DModels/STEAMCONTROLLER/";
        private const int Width = SteamControllerLayout.BaseWidth;
        private const int Height = SteamControllerLayout.BaseHeight;

        private static OverlayElement The(string target)
            => Assert.Single(SteamControllerLayout.Overlays, o => o.TargetName == target);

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
            var art = Load(Folder + ov.ImageFile);
            Assert.Equal((ov.Width, ov.Height), (art.Wide, art.High));
            return art;
        }

        private static byte[] Base()
        {
            var (px, wide, high) = Load(SteamControllerLayout.BasePath);
            Assert.Equal((Width, Height), (wide, high));
            return px;
        }

        /// <summary>Where the 2D view finds a control under the mouse, in the
        /// pixels of the control's box.</summary>
        private static Geometry Hit(OverlayElement ov)
            => (Geometry)typeof(ControllerModel2DView).GetMethod("BuildHitGeometry", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object[] { ov.HitPath, ov.Width, ov.Height });

        [Theory]
        [InlineData("LeftTrigger", "RightTrigger")]
        [InlineData("LeftShoulder", "RightShoulder")]
        [InlineData("ButtonBack", "ButtonStart")]
        [InlineData("LeftTouchpad", "RightTouchpad")]
        [InlineData("LeftTouchpadClick", "RightTouchpadClick")]
        [InlineData("LeftGripZone", "RightGripZone")]
        [InlineData("LeftGrip", "RightGrip")]
        public void TheTwoSidesAreMirrors(string left, string right)
        {
            var (l, r) = (The(left), The(right));
            Assert.Equal((Width - l.X - l.Width, l.Y, l.Width, l.Height), (r.X, r.Y, r.Width, r.Height));
            if (l.ImageFile == "") return;

            var (a, wide, high) = Load(l);
            var (b, _, _) = Load(r);
            for (int y = 0; y < high; y++)
                for (int x = 0; x < wide; x++)
                    Assert.True(a.AsSpan((y * wide + x) * 4, 4).SequenceEqual(b.AsSpan((y * wide + wide - 1 - x) * 4, 4)),
                        $"{left} and {right} differ at {x}, {y}");
        }

        /// <summary>The outline of everything drawn at rest is its own mirror
        /// image.</summary>
        [Fact]
        public void TheOutlineIsItsOwnMirrorImage()
        {
            var rest = Base();
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width / 2; x++)
                    Assert.True(rest[(y * Width + x) * 4 + 3] == rest[(y * Width + Width - 1 - x) * 4 + 3], $"the outline differs at {x}, {y}");
        }

        /// <summary>The picture at rest draws everything that can light, so no
        /// light comes up beside its control or on the empty ground.</summary>
        [Fact]
        public void EveryControlLightsWhereItIsDrawn()
        {
            var rest = Base();
            foreach (var ov in SteamControllerLayout.Overlays.Where(o => o.ImageFile != ""))
            {
                var (art, wide, high) = Load(ov);
                int beside = 0;
                for (int y = 0; y < high; y++)
                    for (int x = 0; x < wide; x++)
                        if (art[(y * wide + x) * 4 + 3] > 0 && rest[(((int)ov.Y + y) * Width + (int)ov.X + x) * 4 + 3] == 0) beside++;
                Assert.True(beside == 0, $"{ov.TargetName} lights {beside} pixels beside the controller");
            }
        }

        /// <summary>The stick is a picture of its own, because it moves. Under
        /// it lies its well, dark all over. Anything of a stick in there would
        /// show as a second one when this one moves.</summary>
        [Fact]
        public void TheStickStandsOverItsEmptyWell()
        {
            var ring = The("LeftThumbRing");
            var (stick, wide, high) = Load(ring);
            var rest = Base();
            int covered = 0;
            for (int y = 0; y < high; y++)
                for (int x = 0; x < wide; x++)
                {
                    if (stick[(y * wide + x) * 4 + 3] < 255) continue;
                    covered++;
                    int at = (((int)ring.Y + y) * Width + (int)ring.X + x) * 4;
                    int brightest = Math.Max(rest[at], Math.Max(rest[at + 1], rest[at + 2]));
                    Assert.True(brightest < 20, $"something as bright as {brightest} lies under the stick at {x}, {y}");
                }
            Assert.True(covered > wide * high * 0.7, $"the stick covers {covered} pixels of its {wide} by {high}");
            Assert.InRange(stick[(high / 2 * wide + wide / 2) * 4 + 1], 20, 60);
        }

        /// <summary>The grip buttons are on the controller's back, so they
        /// stand beside the grips, drawn at rest as well. There is empty ground
        /// between each and the body, where one would claim the clicks of
        /// whatever it covered.</summary>
        [Theory]
        [InlineData("LeftGrip")]
        [InlineData("RightGrip")]
        public void AGripButtonStandsClearOfTheBody(string target)
        {
            var ov = The(target);
            var rest = Base();
            bool Drawn(double x, double y) => rest[((int)y * Width + (int)x) * 4 + 3] > 0;
            Assert.True(Drawn(ov.X + ov.Width / 2, ov.Y + ov.Height / 2), target + " is not drawn at rest");

            int step = ov.X < Width / 2.0 ? 1 : -1;
            double edge = step > 0 ? ov.X + ov.Width : ov.X - 1;
            for (int y = (int)ov.Y; y < ov.Y + ov.Height; y++)
                for (int gap = 1; gap <= 20; gap++)
                    Assert.False(Drawn(edge + step * gap, y), $"something is drawn {gap} pixels beside {target} in row {y}");
        }

        /// <summary>A trackpad is round and leaves the corners of its box
        /// empty, so it answers inside its rim and not beside it. Its touch
        /// surface has no picture to trace and takes the outline of its
        /// click's.</summary>
        [Theory]
        [InlineData("LeftTouchpad")]
        [InlineData("RightTouchpad")]
        [InlineData("LeftTouchpadClick")]
        [InlineData("RightTouchpadClick")]
        public void ARoundTrackpadAnswersInsideItsRimOnly(string target)
        {
            var ov = The(target);
            var hit = Hit(ov);
            for (int turn = 0; turn < 360; turn += 15)
            {
                var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
                Point At(double r) => new((0.5 + r * cos) * ov.Width, (0.5 + r * sin) * ov.Height);
                Assert.True(hit.FillContains(At(0.45)), $"{target} does not answer inside its rim at {turn} degrees");
                Assert.False(hit.FillContains(At(0.55)), $"{target} answers beside its rim at {turn} degrees");
            }
        }

        /// <summary>The left trackpad is read as a d-pad. Each direction
        /// lights and answers on its own side, and the middle stays the
        /// trackpad's own.</summary>
        [Fact]
        public void TheFourDirectionsShareTheLeftTrackpad()
        {
            var sides = new[] { ("DPadUp", 0.5, 0.2), ("DPadDown", 0.5, 0.8), ("DPadLeft", 0.2, 0.5), ("DPadRight", 0.8, 0.5) };
            foreach (var (name, _, _) in sides)
            {
                var ov = The(name);
                var (art, wide, high) = Load(ov);
                var hit = Hit(ov);
                foreach (var (side, u, v) in sides.Append(("the middle", 0.5, 0.5)))
                {
                    bool lights = art[((int)(v * high) * wide + (int)(u * wide)) * 4 + 3] > 0;
                    bool answers = hit.FillContains(new Point(u * ov.Width, v * ov.Height));
                    Assert.True((lights, answers) == (side == name, side == name), $"{name} at {side}: lights {lights}, answers {answers}");
                }
            }
        }

        /// <summary>What the picture adds to a trackpad stands in the middle of
        /// it: the borders of the four directions, and a second stick as large
        /// as the real one, which stays on the trackpad when it is pushed to
        /// its edge.</summary>
        [Theory]
        [InlineData("LeftPadZones", "LeftTouchpad")]
        [InlineData("RightThumbRing", "RightTouchpad")]
        [InlineData("RightThumbButton", "RightTouchpad")]
        public void AnAddedControlStandsInTheMiddleOfItsTrackpad(string target, string trackpad)
        {
            var (ov, pad) = (The(target), The(trackpad));
            Assert.InRange(ov.X + ov.Width / 2 - pad.X - pad.Width / 2, -1, 1);
            Assert.InRange(ov.Y + ov.Height / 2 - pad.Y - pad.Height / 2, -1, 1);
            double travel = ov.ElementType == OverlayElementType.Decal ? 0 : SteamControllerLayout.StickMaxTravel;
            Assert.True(ov.Width / 2 + travel < pad.Width / 2 && ov.Height / 2 + travel < pad.Height / 2, $"{target} reaches beside {trackpad}");

            if (ov.ElementType == OverlayElementType.Decal) return;
            var real = The(target.Replace("Right", "Left"));
            Assert.InRange(ov.Width - real.Width, -1, 1);
            Assert.InRange(ov.Height - real.Height, -1, 1);
        }

        /// <summary>The folder holds the picture at rest and the pictures the
        /// layout names, and nothing else. What these bring for colorways
        /// lies beside them, in files with a second ending or in look.json
        /// (FlatArtFileTests).</summary>
        [Fact]
        public void EveryPictureInTheFolderIsUsed()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PadForge.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);
            var there = Directory.GetFiles(Path.Combine(dir!.FullName, "PadForge.App", "2DModels", "STEAMCONTROLLER")).Select(f => Path.GetFileName(f)!)
                .Where(f => f != "look.json" && f.IndexOf('.') == f.LastIndexOf('.'));
            var used = SteamControllerLayout.Overlays.Select(o => o.ImageFile).Where(f => f != "").Append(Path.GetFileName(SteamControllerLayout.BasePath));
            Assert.Equal(used.Order(StringComparer.Ordinal), there.Order(StringComparer.Ordinal));
        }
    }
}
