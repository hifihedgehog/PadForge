using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Models2D;
using PadForge.Services;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>What a finger presses on the web controller's page. Every
    /// control once answered in a box a fifth wider than its art on each side,
    /// and a bumper's box lay over the trigger behind it. On the pictures of
    /// January 2027 that left a sixth of a trigger or less to press, and on the
    /// Steam Deck's nothing.</summary>
    public class TouchZoneTests
    {
        /// <summary>Every layout as an address asks for it. WLG has pictures
        /// and places of its own.</summary>
        public static IEnumerable<object[]> Layouts
            => PhoneHomePageTests.Layouts().Keys.Concat(WlgLayouts.ByFolder.Keys.Select(folder => InputService.WebLayoutFor(folder) + "&finish=WLG"))
                .Select(type => new object[] { type });

        private static async Task<string> Served(string type, string query = "&zones=1")
        {
            using var run = WebControllerPlainHttpTests.LoopbackRun.Start(localOnly: true);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            return await http.GetStringAsync($"http://127.0.0.1:{run.MainPort}/api/layout?type={type}{query}");
        }

        /// <summary>A layout in the picture's pixels, with an edge around the
        /// picture for the rooms that go past it.</summary>
        private sealed class Board
        {
            public readonly string Json;
            public readonly JsonElement Layout;
            public readonly int Width, Height, Edge;
            /// <summary>The control that shows on a pixel, and the control
            /// whose zone it is in. Null where there is none.</summary>
            public readonly string[,] Shown, Zone;

            public Board(string json)
            {
                Json = json;
                Layout = JsonDocument.Parse(json).RootElement;
                (Width, Height) = (Layout.GetProperty("baseWidth").GetInt32(), Layout.GetProperty("baseHeight").GetInt32());
                Edge = Width / 8;
                Shown = new string[Height + 2 * Edge, Width + 2 * Edge];
                Zone = new string[Height + 2 * Edge, Width + 2 * Edge];
                foreach (var zone in Layout.GetProperty("zones").EnumerateObject())
                {
                    var line = zone.Value.EnumerateArray().Select(v => v.GetInt32() + Edge).ToArray();
                    for (int y = 0; y < Zone.GetLength(0); y++)
                    {
                        // Where the outline crosses the middle of this row.
                        var cross = new List<double>();
                        for (int i = 0; i < line.Length; i += 2)
                        {
                            int x1 = line[i], y1 = line[i + 1], x2 = line[(i + 2) % line.Length], y2 = line[(i + 3) % line.Length];
                            if (y1 <= y != y2 <= y) cross.Add(x1 + (y + 0.5 - y1) * (x2 - x1) / (y2 - y1));
                        }
                        cross.Sort();
                        for (int i = 0; i < cross.Count; i += 2)
                            for (int x = (int)Math.Ceiling(cross[i] - 0.5); x + 0.5 < cross[i + 1]; x++) Zone[y, x] = zone.Name;
                    }
                }

                // The triggers behind the body first, then the rest, the later
                // one in front.
                var body = Alpha(Layout.GetProperty("basePath").GetString(), Width, Height);
                var overlays = Overlays.ToList();
                foreach (var o in overlays.Where(o => Text(o, "type") == "triggerBase"))
                    Draw(o, Text(o, "image"), Text(o, "target").Replace("Base", ""), (x, y) => body(x, y) <= 128);
                foreach (var o in overlays.Where(o => NameOf(o) != null && !overlays.Any(b => Text(b, "target") == Text(o, "target") + "Base")))
                    Draw(o, Text(o, "type") != "touchpad" ? Text(o, "image")
                        : Text(overlays.Single(c => Text(c, "target") == Text(o, "target") + "Click"), "image"), NameOf(o), (_, _) => true);
            }

            public IEnumerable<JsonElement> Overlays => Layout.GetProperty("overlays").EnumerateArray();
            public static string Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) ? v.ToString() : null;
            public static (int X, int Y, int W, int H) BoxOf(JsonElement o)
                => (o.GetProperty("x").GetInt32(), o.GetProperty("y").GetInt32(), o.GetProperty("w").GetInt32(), o.GetProperty("h").GetInt32());

            /// <summary>The control an entry belongs to, or null for art that
            /// is none by itself.</summary>
            public static string NameOf(JsonElement o)
            {
                string type = Text(o, "type"), name = Text(o, "target");
                return Text(o, "inputKind") == "none" || type is "triggerBase" or "stickClick" or "decal" || name.EndsWith("TouchpadClick") ? null
                    : name.StartsWith("DPad") ? "DPad" : name;
            }

            private void Draw(JsonElement o, string image, string name, Func<int, int, bool> free)
            {
                var (left, top, w, h) = BoxOf(o);
                var alpha = Alpha(image, w, h);
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (alpha(x, y) > 40 && free(left + x, top + y)) Shown[top + y + Edge, left + x + Edge] = name;
            }

            /// <summary>A picture's alpha at the size it is drawn. The
            /// touchpads of the Sony pads have no art, only a box.</summary>
            private static Func<int, int, int> Alpha(string image, int wide, int high)
            {
                if (image.EndsWith('/')) return (_, _) => 255;
                // Behind the file stands the mark a browser keeps it by.
                var bmp = new FormatConvertedBitmap(EmbeddedBitmaps.Load(image.Split('?')[0]), PixelFormats.Bgra32, null, 0);
                int w = bmp.PixelWidth, h = bmp.PixelHeight;
                var px = new byte[w * h * 4];
                bmp.CopyPixels(px, w * 4, 0);
                return (x, y) => px[((int)((y + 0.5) * h / high) * w + (int)((x + 0.5) * w / wide)) * 4 + 3];
            }

            /// <summary>The pixels on which a control shows, from the top
            /// down.</summary>
            public IEnumerable<(int X, int Y)> Of(string name) =>
                from y in Enumerable.Range(0, Shown.GetLength(0)) from x in Enumerable.Range(0, Shown.GetLength(1)) where Shown[y, x] == name select (x, y);
        }

        /// <summary>All that shows of a control is its own, to within a pixel
        /// of the picture, which is less than half of one on a phone. The page
        /// lays the sticks and the plain touchpads out itself, and no zone
        /// goes over those.</summary>
        [Theory]
        [MemberData(nameof(Layouts))]
        public async Task EveryControlAnswersWhereItShows(string type)
        {
            var board = new Board(await Served(type));
            var zones = board.Layout.GetProperty("zones").EnumerateObject().Select(z => z.Name).ToHashSet();
            Assert.Equal(board.Overlays.Where(o => Board.Text(o, "inputKind") != null && Board.Text(o, "type") != "stickRing").Select(Board.NameOf).Where(n => n != null).ToHashSet(), zones);

            var wrong = new Dictionary<(string Shown, string Answers), int>();
            for (int y = 0; y < board.Shown.GetLength(0); y++)
                for (int x = 0; x < board.Shown.GetLength(1); x++)
                {
                    if (board.Shown[y, x] is not { } name) continue;
                    string own = zones.Contains(name) ? name : null;
                    bool near = false;
                    for (int n = 0; n < 9 && !near; n++) near = board.Zone[y + n / 3 - 1, x + n % 3 - 1] == own;
                    if (!near) wrong[(name, board.Zone[y, x])] = wrong.GetValueOrDefault((name, board.Zone[y, x])) + 1;
                }
            Assert.Empty(wrong);
        }

        /// <summary>A finger that lands beside a control still finds it or its
        /// neighbor. A trigger is found from an eighth of the picture above it
        /// and outside it.</summary>
        [Theory]
        [MemberData(nameof(Layouts))]
        public async Task TheRoomAroundAControlAnswersToo(string type)
        {
            var board = new Board(await Served(type));
            var own = board.Overlays.Where(o => Board.Text(o, "type") is "stickRing" or "touchpad" && Board.Text(o, "inputKind") != "none")
                .Select(o => (Box: Board.BoxOf(o), Wide: Board.Text(o, "type") == "stickRing" ? 2 : 1)).ToList();
            foreach (var o in board.Overlays.Where(o => Board.NameOf(o) is not (null or "DPad") && Board.Text(o, "type") is "button" or "trigger"))
            {
                var shown = board.Of(Board.NameOf(o)).Select(p => (X: p.X - board.Edge, Y: p.Y - board.Edge)).ToList();
                int l = shown.Min(p => p.X), t = shown[0].Y, w = shown.Max(p => p.X) - l, h = shown[^1].Y - t;
                foreach (var (x, y) in new[] { (l - w / 10, t + h / 2), (l + w + w / 10, t + h / 2), (l + w / 2, t - h / 10), (l + w / 2, t + h + h / 10) })
                    Assert.True(board.Zone[y + board.Edge, x + board.Edge] != null || own.Any(p =>
                        Math.Abs(2 * (x - p.Box.X) - p.Box.W) <= p.Box.W * p.Wide && Math.Abs(2 * (y - p.Box.Y) - p.Box.H) <= p.Box.H * p.Wide),
                        $"{Board.Text(o, "target")}: nobody answers at {x}, {y}");
            }

            foreach (var (name, side) in new[] { ("LeftTrigger", -1), ("RightTrigger", 1) })
            {
                var shown = board.Of(name).ToList();
                var (topX, topY) = shown[0];
                int halfY = (topY + shown[^1].Y) / 2, outX = side * shown.Where(p => p.Y == halfY).Max(p => side * p.X);
                for (int far = 1; far <= board.Edge; far++)
                {
                    Assert.Equal(name, board.Zone[topY - far, topX]);
                    Assert.Equal(name, board.Zone[halfY, outX + side * far]);
                }
            }
        }

        /// <summary>The page's own code, from a control's element to what it
        /// sends. A finger at the top and one at the bottom of what shows of a
        /// control send that control.</summary>
        [Theory]
        [MemberData(nameof(Layouts))]
        public async Task AFingerPressesTheControlItIsOn(string type)
        {
            var board = new Board(await Served(type));
            string script = ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "js", "controller_client.js").Replace("\r", "");
            int from = script.IndexOf("    // ── Touch zones ──", StringComparison.Ordinal), to = script.IndexOf("    // ── Analog sticks via nipplejs ──", StringComparison.Ordinal);
            Assert.True(from >= 0 && to > from);
            // The picture stands on the page at half its size.
            var page = new PageScript()
                .Run("var layout = " + board.Json + ", overlayImages = {}, releaseFns = [], resyncFns = [];")
                .Run("var touchLayer = new Node({ left: 40, top: 20, width: layout.baseWidth / 2, height: layout.baseHeight / 2 });")
                .Run("function send(what) { said.push(what); } function haptic() {} function moveStickOverlay() {}")
                .Run(script[from..to])
                .Run("""
                    setupTouchZones();
                    touchLayer.children.forEach(function (c) {
                        function part(side, whole) { return parseFloat(c.style[side]) / 100 * whole; }
                        c.at = { left: 40 + part("left", layout.baseWidth / 2), top: 20 + part("top", layout.baseHeight / 2), width: part("width", layout.baseWidth / 2), height: part("height", layout.baseHeight / 2) };
                    });
                    """);

            var zones = new List<(int Child, Geometry Cut)>();
            for (int i = 0; i < page.Number("touchLayer.children.length"); i++)
            {
                if (page.Text($"touchLayer.children[{i}].className") != "touch-zone") continue;
                var at = JsonSerializer.Deserialize<Dictionary<string, double>>(page.Json($"touchLayer.children[{i}].at"));
                var corners = Regex.Matches(page.Text($"touchLayer.children[{i}].style.clipPath"), @"([\d.-]+)% ([\d.-]+)%")
                    .Select(m => new Point(at["left"] + double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 100 * at["width"],
                        at["top"] + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 100 * at["height"])).ToList();
                // A browser holds a finger's whole width against the outline
                // of every zone near it. With some hundred corners in each, a
                // touch took a second and a half.
                Assert.InRange(corners.Count, 4, 100);
                var cut = new StreamGeometry();
                using (var draw = cut.Open()) { draw.BeginFigure(corners[0], true, true); draw.PolyLineTo(corners, false, false); }
                zones.Add((i, cut));
            }
            Assert.Equal(board.Layout.GetProperty("zones").EnumerateObject().Count(), zones.Count);

            foreach (var control in board.Layout.GetProperty("zones").EnumerateObject())
            {
                var entry = board.Overlays.First(o => Board.NameOf(o) == control.Name);
                string kind = Board.Text(entry, "inputKind"), code = Board.Text(entry, "inputCode");
                string[] sends = kind == "stick" ? new[] { "axis " + code, "axis " + (int.Parse(code) + 1) } : new[] { kind is "dpad" or "pov" ? "pov 0" : kind + " " + code };
                // Two pixels in from the edge of what shows.
                var inner = board.Of(control.Name).Where(p => new[] { (X: -2, Y: 0), (X: 2, Y: 0), (X: 0, Y: -2), (X: 0, Y: 2) }
                    .All(d => board.Shown[p.Y + d.Y, p.X + d.X] == control.Name)).ToList();
                foreach (var (px, py) in new[] { inner[0], inner[^1] })
                {
                    var finger = new Point(40 + (px - board.Edge + 0.5) / 2, 20 + (py - board.Edge + 0.5) / 2);
                    int child = zones.Last(z => z.Cut.FillContains(finger, 0.01, ToleranceType.Absolute)).Child;
                    page.Run(FormattableString.Invariant($"advance(20); touch(touchLayer.children[{child}], 'touchstart', [[1, {finger.X}, {finger.Y}]]);"));
                    Assert.Equal(sends, JsonSerializer.Deserialize<string[]>(page.Json("news().map(function (m) { return m.kind + ' ' + m.code; })")));
                    page.Run($"touch(touchLayer.children[{child}], 'touchend', [[1, 0, 0]]); news();");
                }
            }
        }

        /// <summary>The home page's cards and the display page draw a layout
        /// and press nothing, so they do not ask for the zones and no art is
        /// read for them.</summary>
        [Fact]
        public async Task OnlyThePageThatPlaysGetsTheZones()
        {
            Assert.DoesNotContain("\"zones\"", await Served("ds4", ""));
            Assert.Contains("encodeURIComponent(layoutType) + \"&zones=1\"", ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "js", "controller_client.js"));
            Assert.DoesNotContain("zones=1", ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "js", "layout_view.js"));
        }
    }
}
