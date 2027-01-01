using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Models2D;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The 2D picture of the 2026 Steam Controller, which is drawn
    /// from its 3D model. Its two sides are mirrors, a control lights where it
    /// is drawn, and a finger on one of its canted trackpads is shown and read
    /// along the pad's own edges.</summary>
    public class SteamController2PictureTests
    {
        private const string Folder = "2DModels/STEAMCONTROLLER2/";
        private const int Width = SteamController2Layout.BaseWidth;
        private const int Height = SteamController2Layout.BaseHeight;

        private static OverlayElement The(string target)
            => Assert.Single(SteamController2Layout.Overlays, o => o.TargetName == target);

        private static PadTouchArea AreaOf(OverlayElement pad)
            => PadTouchArea.Measure(EmbeddedBitmaps.Load(Folder + The(pad.TargetName + "Click").ImageFile));

        /// <summary>A picture's pixels, four bytes each with the alpha last,
        /// and how wide it is.</summary>
        private static (byte[] Pixels, int Wide, int High) Load(string file)
        {
            var bmp = EmbeddedBitmaps.Load(Folder + file);
            Assert.NotNull(bmp);
            var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
            var px = new byte[conv.PixelWidth * conv.PixelHeight * 4];
            conv.CopyPixels(px, conv.PixelWidth * 4, 0);
            return (px, conv.PixelWidth, conv.PixelHeight);
        }

        [Theory]
        [InlineData("LeftTrigger", "RightTrigger")]
        [InlineData("LeftShoulder", "RightShoulder")]
        [InlineData("LeftThumbRing", "RightThumbRing")]
        [InlineData("LeftThumbButton", "RightThumbButton")]
        [InlineData("LeftTouchpad", "RightTouchpad")]
        [InlineData("LeftTouchpadClick", "RightTouchpadClick")]
        [InlineData("ButtonBack", "ButtonStart")]
        [InlineData("Paddle2", "Paddle1")]
        [InlineData("Paddle4", "Paddle3")]
        public void TheTwoSidesAreMirrors(string left, string right)
        {
            var (l, r) = (The(left), The(right));
            Assert.Equal((Width - l.X - l.Width, l.Y, l.Width, l.Height), (r.X, r.Y, r.Width, r.Height));
            Assert.Equal(l.Frame == null, r.Frame == null);
            if (l.Frame != null)
            {
                Assert.Equal(Width, l.Frame.CenterX + r.Frame.CenterX, 6);
                Assert.Equal((l.Frame.CenterY, l.Frame.Width, l.Frame.Height, -l.Frame.Angle),
                    (r.Frame.CenterY, r.Frame.Width, r.Frame.Height, r.Frame.Angle));
            }
            if (l.ImageFile == "") return;

            var (a, wide, high) = Load(l.ImageFile);
            var (b, _, _) = Load(r.ImageFile);
            Assert.Equal(a.Length, b.Length);
            for (int y = 0; y < high; y++)
                for (int x = 0; x < wide; x++)
                    Assert.True(a.AsSpan((y * wide + x) * 4, 4).SequenceEqual(b.AsSpan((y * wide + wide - 1 - x) * 4, 4)),
                        $"{left} and {right} differ at {x}, {y}");
        }

        /// <summary>The picture at rest draws everything that can light, so
        /// no light comes up beside its control or on the empty ground. Each
        /// piece of art is drawn for its place, one pixel to one.</summary>
        [Fact]
        public void EveryControlLightsWhereItIsDrawn()
        {
            var (rest, wide, high) = Load(Path.GetFileName(SteamController2Layout.BasePath));
            Assert.Equal((Width, Height), (wide, high));
            foreach (var ov in SteamController2Layout.Overlays.Where(o => o.ImageFile != ""))
            {
                var (art, w, h) = Load(ov.ImageFile);
                Assert.Equal((ov.Width, ov.Height), (w, h));
                int off = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (art[(y * w + x) * 4 + 3] > 128 && rest[(((int)ov.Y + y) * wide + (int)ov.X + x) * 4 + 3] <= 128) off++;
                Assert.True(off == 0, $"{ov.TargetName} lights {off} pixels beside the controller");
            }
        }

        /// <summary>A finger that runs along an edge of a canted pad stays as
        /// far from that edge all the way. Read against the pad's upright box
        /// it ran toward the edge, or off it, by 30 pixels.</summary>
        [Theory]
        [InlineData("LeftTouchpad")]
        [InlineData("RightTouchpad")]
        public void AFingerRunsAlongTheEdgesOfACantedPad(string target)
        {
            var pad = The(target);
            var area = AreaOf(pad);
            Assert.NotNull(area);

            foreach (var (du, dv) in new[] { (0.0, -1.0), (0.0, 1.0), (-1.0, 0.0), (1.0, 0.0) })
            {
                var gaps = Enumerable.Range(0, 13).Select(i =>
                {
                    // A tenth of the pad from one edge, 0.2 to 0.8 along it.
                    double along = 0.2 + i * 0.05;
                    double u = du == 0 ? along : 0.5 + 0.4 * du, v = dv == 0 ? along : 0.5 + 0.4 * dv;
                    Point at = ControllerModel2DView.FingerPoint(pad, area, u, v);
                    Vector toEdge = ControllerModel2DView.FingerPoint(pad, null, u + du, v + dv) - at;
                    toEdge.Normalize();
                    int steps = 0;
                    for (Point p = at; area.Contains((p.X - pad.X) / pad.Width, (p.Y - pad.Y) / pad.Height); p += toEdge / 4) steps++;
                    return steps / 4.0;
                }).ToList();
                Assert.True(gaps.Max() - gaps.Min() < 4, $"{target}: from {gaps.Min()} to {gaps.Max()} pixels of room toward {du}, {dv}");
            }
        }

        /// <summary>The corner readings show in the pad's corners. Read
        /// against the upright box they showed more than 30 pixels beside
        /// them.</summary>
        [Theory]
        [InlineData("LeftTouchpad")]
        [InlineData("RightTouchpad")]
        public void ACornerReadingLandsInThePadsCorner(string target)
        {
            var pad = The(target);
            var area = AreaOf(pad);
            var middle = new Point(pad.X + pad.Width / 2, pad.Y + pad.Height / 2);
            foreach (var (u, v) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) })
            {
                // The pad's corner is its point farthest from the middle on
                // that side.
                Point corner = middle;
                for (int y = 0; y < area.Height; y++)
                    for (int x = 0; x < area.Width; x++)
                    {
                        double nx = x / (area.Width - 1.0), ny = y / (area.Height - 1.0);
                        if (nx < 0.5 == (u == 1) || ny < 0.5 == (v == 1) || !area.Contains(nx, ny)) continue;
                        var p = new Point(pad.X + nx * pad.Width, pad.Y + ny * pad.Height);
                        if ((p - middle).Length > (corner - middle).Length) corner = p;
                    }
                Point at = ControllerModel2DView.FingerPoint(pad, area, u, v);
                Assert.True((at - corner).Length < 8, $"{target}: the reading {u}, {v} shows at {at}, and the corner is {corner}");
            }
        }

        /// <summary>A pad that stands upright has no frame, and its readings
        /// are its box's, to the last bit.</summary>
        [Fact]
        public void AnUprightPadReadsItsBox()
        {
            var layouts = new[]
            {
                DS4Layout.Overlays, DualSenseLayout.Overlays, DualSenseEdgeLayout.Overlays,
                SteamDeckLayout.Overlays, SteamControllerLayout.Overlays,
            };
            var pads = layouts.SelectMany(l => l).Where(o => o.ElementType == OverlayElementType.Touchpad).ToList();
            Assert.Equal(7, pads.Count);
            foreach (var pad in pads)
            {
                Assert.Null(pad.Frame);
                for (double u = 0; u <= 1; u += 0.125)
                    for (double v = 0; v <= 1; v += 0.125)
                        Assert.Equal(new Point(pad.X + u * pad.Width, pad.Y + v * pad.Height),
                            ControllerModel2DView.FingerPoint(pad, null, u, v));
            }
        }

        // The web controller page's own code for a pad's touch surface and
        // its click pill, run on stand-in elements at half the picture's size.
        private static PageScript Page(string layout)
        {
            string script = ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "js", "controller_client.js").Replace("\r", "");
            string Part(string from, string to)
            {
                int start = script.IndexOf(from, StringComparison.Ordinal);
                int end = script.IndexOf(to, start + 1, StringComparison.Ordinal);
                Assert.True(start >= 0 && end > start, from);
                return script.Substring(start, end - start);
            }
            return new PageScript()
                .Run("var layout = " + layout + ", releaseFns = [];")
                .Run("var touchLayer = new Node({ left: 40, top: 20, width: layout.baseWidth / 2, height: layout.baseHeight / 2 });")
                .Run("function send(what) { said.push(what); } function bindTouchpadClickZone() {}")
                .Run("function entry(target) { return layout.overlays.filter(function (o) { return o.target === target; })[0]; }")
                .Run("function made() { return touchLayer.children[touchLayer.children.length - 1]; }")
                .Run("function share(side) { return parseFloat(made().style[side]) / 100; }")
                .Run(Part("    function setupTouchpadClickPill(ov) {", "    function bindTouchpadClickZone(zone, ov) {"))
                .Run(Part("    // Where a pad lies before it is turned.", "    function setupDpadZone(dpadOverlays) {"));
        }

        private static async Task<string> ServedLayout(string type)
        {
            using var run = WebControllerPlainHttpTests.LoopbackRun.Start(localOnly: true);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            return await http.GetStringAsync($"http://127.0.0.1:{run.MainPort}/api/layout?type={type}");
        }

        /// <summary>The web page lays a canted pad's touch surface over the
        /// pad as it is turned and reads a finger along the pad's edges: one
        /// put down on the picture's point for a reading sends that reading,
        /// and its dot stands under it.</summary>
        [Fact]
        public async Task ThePageReadsACantedPadAlongItsEdges()
        {
            string layout = await ServedLayout("steamcontroller2");
            foreach (var pad in new[] { The("LeftTouchpad"), The("RightTouchpad") })
            {
                var page = Page(layout).Run($"setupTouchpadZone(entry('{pad.TargetName}'), layout);");
                var frame = pad.Frame;
                Assert.Equal(frame.CenterX / Width, page.Number("share('left') + share('width') / 2"), 9);
                Assert.Equal(frame.CenterY / Height, page.Number("share('top') + share('height') / 2"), 9);
                Assert.Equal(frame.Width / Width, page.Number("share('width')"), 9);
                Assert.Equal(frame.Height / Height, page.Number("share('height')"), 9);
                Assert.Equal(FormattableString.Invariant($"rotate({frame.Angle}deg)"), page.Text("made().style.transform"));

                foreach (var (u, v) in new[] { (0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0), (0.5, 0.5), (0.1, 0.35), (0.8, 0.9) })
                {
                    var (x, y) = frame.At(u, v);
                    page.Run(FormattableString.Invariant($"touch(made(), 'touchstart', [[1, {40 + x / 2}, {20 + y / 2}]]);"));
                    Assert.Equal("[true,0]", page.Json("[said[0].down, said[0].finger]"));
                    Assert.Equal(u, page.Number("said[0].x"), 9);
                    Assert.Equal(v, page.Number("said[0].y"), 9);
                    Assert.Equal("block", page.Text("made().children[0].style.display"));
                    Assert.Equal(u * 100, page.Number("parseFloat(made().children[0].style.left)"), 6);
                    Assert.Equal(v * 100, page.Number("parseFloat(made().children[0].style.top)"), 6);
                    page.Run("touch(made(), 'touchend', [[1, 0, 0]]); news();");
                }
                // A finger that slides off the pad stays on its edge.
                var (offX, offY) = frame.At(1.3, 0.25);
                page.Run(FormattableString.Invariant($"touch(made(), 'touchstart', [[1, 100, 100]]); news(); touch(made(), 'touchmove', [[1, {40 + offX / 2}, {20 + offY / 2}]]);"));
                Assert.Equal(1, page.Number("said[0].x"));
                Assert.Equal(0.25, page.Number("said[0].y"), 9);
            }
        }

        /// <summary>The click pill stands along a canted pad's outer edge,
        /// turned with it.</summary>
        [Theory]
        [InlineData("LeftTouchpad", -1)]
        [InlineData("RightTouchpad", 1)]
        public async Task TheClickPillStandsAlongACantedPad(string target, int side)
        {
            var frame = The(target).Frame;
            var page = Page(await ServedLayout("steamcontroller2")).Run($"setupTouchpadClickPill(entry('{target}Click'));");
            Assert.Equal(FormattableString.Invariant($"{frame.Angle}deg"), page.Text("made().style.rotate"));
            Assert.Equal(frame.Height, page.Number("share('height')") * Height, 6);
            double wide = page.Number("share('width')") * Width;
            var (x, y) = frame.At(0.5 + side * (0.5 + wide / 2 / frame.Width), 0.5);
            Assert.Equal(x, page.Number("share('left') + share('width') / 2") * Width, 6);
            Assert.Equal(y, page.Number("share('top') + share('height') / 2") * Height, 6);
        }

        /// <summary>An upright pad's entry says nothing of a frame, and the
        /// page lays its surface and its pill out by its box.</summary>
        [Fact]
        public async Task ThePageLeavesAnUprightPadAsItWas()
        {
            string layout = await ServedLayout("steamdeck");
            using (var doc = JsonDocument.Parse(layout))
                Assert.All(doc.RootElement.GetProperty("overlays").EnumerateArray(), o => Assert.False(o.TryGetProperty("frame", out _)));
            var pad = Assert.Single(SteamDeckLayout.Overlays, o => o.TargetName == "LeftTouchpad");

            var page = Page(layout).Run("setupTouchpadZone(entry('LeftTouchpad'), layout);");
            Assert.Equal((pad.X, pad.Y, pad.Width, pad.Height), (
                Math.Round(page.Number("share('left')") * SteamDeckLayout.BaseWidth, 6), Math.Round(page.Number("share('top')") * SteamDeckLayout.BaseHeight, 6),
                Math.Round(page.Number("share('width')") * SteamDeckLayout.BaseWidth, 6), Math.Round(page.Number("share('height')") * SteamDeckLayout.BaseHeight, 6)));
            page.Run("setupTouchpadClickPill(entry('LeftTouchpadClick'));");
            Assert.Equal(pad.X, page.Number("share('left') + share('width')") * SteamDeckLayout.BaseWidth, 6);
            Assert.Equal(pad.Y, page.Number("share('top')") * SteamDeckLayout.BaseHeight, 6);
            Assert.True(page.Is("touchLayer.children.every(function (c) { return !c.style.transform && !c.style.rotate; })"));
        }
    }
}
