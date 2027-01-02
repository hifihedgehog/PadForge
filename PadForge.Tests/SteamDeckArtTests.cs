using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Models2D;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Steam Deck's 2D art, which the Buttons picture and the web
    /// controller's Deck page both draw. tools/steam_deck_art.py draws it from
    /// the Deck's 3D model.
    /// </summary>
    public class SteamDeckArtTests
    {
        private static string ArtPath(string file)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PadForge.sln")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return Path.Combine(dir!.FullName, "PadForge.App", "2DModels", "STEAMDECK", file);
        }

        /// <summary>A picture's pixels, four bytes each with the alpha last,
        /// and its size.</summary>
        private static (byte[] Pixels, int Width, int Height) Load(string name)
        {
            BitmapSource art;
            using (var file = File.OpenRead(ArtPath(name)))
                art = new FormatConvertedBitmap(BitmapFrame.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
            var pixels = new byte[art.PixelWidth * art.PixelHeight * 4];
            art.CopyPixels(pixels, art.PixelWidth * 4, 0);
            return (pixels, art.PixelWidth, art.PixelHeight);
        }

        private static OverlayElement The(string target)
            => Assert.Single(SteamDeckLayout.Overlays, o => o.TargetName == target);

        /// <summary>A green line one pixel wide ran down the left edge of the
        /// Deck's screen: the screen's first column was green, where every
        /// other column of the screen is the screen's own dark
        /// color.</summary>
        [Fact]
        public void TheDecksScreenIsOneColorFromEdgeToEdge()
        {
            var (pixels, width, height) = Load("SD_base.png");
            uint At(int x, int y) => BitConverter.ToUInt32(pixels, (y * width + x) * 4);

            // The screen's color is the color at the art's middle. The screen
            // runs out from there, left, right, up and down, to the bezel.
            int cx = width / 2, cy = 500;
            uint screen = At(cx, cy);
            int left = cx, right = cx, top = cy, bottom = cy;
            while (left > 0 && At(left - 1, cy) == screen) left--;
            while (right < width - 1 && At(right + 1, cy) == screen) right++;
            while (top > 0 && At(cx, top - 1) == screen) top--;
            while (bottom < height - 1 && At(cx, bottom + 1) == screen) bottom++;

            // The bezel around the screen is as wide on the left as on the
            // right: the art is drawn about its middle.
            Assert.True(left + right == width - 1,
                $"the screen runs from column {left} to {right} of {width}, so it stands off center; column {left - 1} is #{At(left - 1, cy):X8}");

            // Every pixel of the screen is the screen's color, on every row.
            for (int y = top; y <= bottom; y++)
                for (int x = left; x <= right; x++)
                {
                    uint seen = At(x, y);
                    Assert.True(seen == screen, $"column {x}, row {y} is #{seen:X8} inside a screen of #{screen:X8}");
                }
        }

        /// <summary>The folder holds the picture at rest and the pictures the
        /// layout names, and nothing else. What these bring for colorways
        /// lies beside them, in files with a second ending or in look.json
        /// (FlatArtFileTests).</summary>
        [Fact]
        public void EveryPictureInTheFolderIsUsed()
        {
            var used = SteamDeckLayout.Overlays.Select(o => o.ImageFile).Where(f => f != "").Append(Path.GetFileName(SteamDeckLayout.BasePath));
            var there = Directory.GetFiles(Path.GetDirectoryName(ArtPath("x"))!).Select(f => Path.GetFileName(f)!)
                .Where(f => f != "look.json" && f.IndexOf('.') == f.LastIndexOf('.'));
            Assert.Equal(used.Distinct().Order(StringComparer.Ordinal), there.Order(StringComparer.Ordinal));
        }

        /// <summary>The Deck's two halves are mirror images, in the layout and
        /// in every press picture.</summary>
        [Theory]
        [InlineData("LeftTrigger", "RightTrigger")]
        [InlineData("LeftShoulder", "RightShoulder")]
        [InlineData("LeftThumbRing", "RightThumbRing")]
        [InlineData("LeftThumbButton", "RightThumbButton")]
        [InlineData("LeftTouchpad", "RightTouchpad")]
        [InlineData("LeftTouchpadClick", "RightTouchpadClick")]
        [InlineData("ButtonBack", "ButtonStart")]
        [InlineData("ButtonGuide", "ButtonQuickAccess")]
        [InlineData("Paddle2", "Paddle1")]
        [InlineData("Paddle4", "Paddle3")]
        public void TheTwoSidesAreMirrors(string left, string right)
        {
            var (l, r) = (The(left), The(right));
            Assert.Equal((SteamDeckLayout.BaseWidth - l.X - l.Width, l.Y, l.Width, l.Height), (r.X, r.Y, r.Width, r.Height));
            if (l.ImageFile == "") return;

            var (a, width, height) = Load(l.ImageFile);
            var (b, _, _) = Load(r.ImageFile);
            Assert.Equal(a.Length, b.Length);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    Assert.True(a.AsSpan((y * width + x) * 4, 4).SequenceEqual(b.AsSpan((y * width + width - 1 - x) * 4, 4)),
                        $"{left} and {right} differ at {x}, {y}");
        }

        /// <summary>The picture at rest draws everything that can light, so no
        /// light comes up beside its control. Each picture is drawn for its
        /// place, one pixel to one.</summary>
        [Fact]
        public void EveryControlLightsWhereItIsDrawn()
        {
            var (rest, width, height) = Load("SD_base.png");
            Assert.Equal((SteamDeckLayout.BaseWidth, SteamDeckLayout.BaseHeight), (width, height));
            foreach (var ov in SteamDeckLayout.Overlays.Where(o => o.ImageFile != ""))
            {
                var (art, w, h) = Load(ov.ImageFile);
                Assert.Equal((ov.Width, ov.Height), (w, h));
                int beside = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (art[(y * w + x) * 4 + 3] > 128 && rest[(((int)ov.Y + y) * width + (int)ov.X + x) * 4 + 3] <= 128) beside++;
                Assert.True(beside == 0, $"{ov.TargetName} lights {beside} pixels beside itself");
            }
        }

        /// <summary>L4, L5, R4 and R5 are on the Deck's back, so they stand
        /// beside its body. Each is a piece of its own, and the gap around it
        /// is wide enough to stay open in a small picture.</summary>
        [Fact]
        public void TheRearButtonsStandClearOfTheBodyAndOfEachOther()
        {
            const int Gap = 16;
            var (rest, width, height) = Load("SD_base.png");

            // Number the picture's pieces.
            var piece = new int[width * height];
            int pieces = 0;
            var open = new Stack<int>();
            for (int start = 0; start < piece.Length; start++)
            {
                if (piece[start] != 0 || rest[start * 4 + 3] == 0) continue;
                piece[start] = ++pieces;
                open.Push(start);
                while (open.TryPop(out int at))
                    foreach (int next in new[] { at % width > 0 ? at - 1 : at, at % width < width - 1 ? at + 1 : at, at - width, at + width })
                        if (next >= 0 && next < piece.Length && piece[next] == 0 && rest[next * 4 + 3] != 0)
                        {
                            piece[next] = pieces;
                            open.Push(next);
                        }
            }
            Assert.Equal(5, pieces);

            int PieceAt(double x, double y) => piece[(int)y * width + (int)x];
            var own = SteamDeckLayout.Overlays.Where(o => o.TargetName.StartsWith("Paddle", StringComparison.Ordinal))
                .Select(o => PieceAt(o.X + o.Width / 2, o.Y + o.Height / 2))
                .Append(PieceAt(width / 2, height / 2));
            Assert.Equal(5, own.Distinct().Count(p => p != 0));

            // Along every row and every column, one piece ends well before
            // the next one begins.
            void Walk(int lines, int length, Func<int, int, int> at, string way)
            {
                for (int line = 0; line < lines; line++)
                    for (int i = 0, last = -Gap, seen = 0; i < length; i++)
                    {
                        int here = piece[at(line, i)];
                        if (here == 0) continue;
                        Assert.True(seen == 0 || here == seen || i - last > Gap, $"only {i - last - 1} pixels are open in {way} {line}");
                        (last, seen) = (i, here);
                    }
            }
            Walk(height, width, (line, i) => line * width + i, "row");
            Walk(width, height, (line, i) => i * width + line, "column");
        }

        /// <summary>A stick's cap is a picture of its own, and under it the
        /// picture at rest shows the empty well with the light dome at its
        /// bottom. A cap left in there would show as a second stick when the
        /// stick moves.</summary>
        [Theory]
        [InlineData("LeftThumbRing")]
        [InlineData("RightThumbRing")]
        public void AMovedStickLeavesAnEmptyWell(string target)
        {
            var (rest, width, _) = Load("SD_base.png");
            var ring = The(target);
            var (cap, w, h) = Load(ring.ImageFile);
            int middle = (int)(ring.Y + ring.Height / 2) * width + (int)(ring.X + ring.Width / 2);
            Assert.True(rest[middle * 4 + 1] > 130, "the well is not empty");
            Assert.True(cap[(h / 2 * w + w / 2) * 4 + 1] < 40 && cap[(h / 2 * w + w / 2) * 4 + 3] == 255, "the cap is not whole");
        }
    }
}
