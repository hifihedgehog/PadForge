using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PadForge.Common.TouchController;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Touch Controller's placement rules (#599), each held as a rule
    /// on the four starters and on pads made from a seed, as the store keeps
    /// them, on screens from 800 by 480 to 3840 by 2160 held both ways: sizes
    /// kept against the screen's shorter side, each group anchored to its
    /// edge or the middle and to the bottom, the whole pad drawn smaller
    /// where groups would meet or leave the screen and only then, the two
    /// arrangements, the first edit on a screen held the other way, and
    /// Auto-fit. A table of the starters' rectangles on named screens pins
    /// the numbers, so a change to the math shows.
    /// </summary>
    public class TouchControllerPlacementTests
    {
        // Screens from 800 by 480 to 3840 by 2160, held both ways.
        internal static readonly (int W, int H)[] Screens =
        {
            (800, 480), (1024, 600), (1024, 768), (1280, 720), (1280, 800), (1366, 768), (1600, 900),
            (1920, 1080), (1920, 1200), (2160, 1440), (2560, 1440), (2560, 1600), (2880, 1920), (3440, 1440), (3840, 2160),
        };

        internal static IEnumerable<(int W, int H)> BothWays()
        {
            foreach (var (w, h) in Screens) { yield return (w, h); yield return (h, w); }
        }

        // A small fixed generator, so a pad that fails can be made again
        // from its number.
        private sealed class Seeded
        {
            private ulong _s;
            public Seeded(int seed) { _s = (ulong)seed * 0x9E3779B97F4A7C15UL + 1; }
            public double Next()
            {
                _s ^= _s << 13; _s ^= _s >> 7; _s ^= _s << 17;
                return (_s >> 11) * (1.0 / (1UL << 53));
            }
            public int Int(int below) => (int)(Next() * below);
        }

        private static readonly string[] Kinds = { "button", "stick", "slider", "dpad", "touch" };

        /// <summary>A pad as the store keeps one: one to twenty controls of
        /// any kind, anywhere, of any size, made on a screen of any shape,
        /// some with a second arrangement, some with no screen's shape (read
        /// as made on the fallback), and some packed so close that the pad
        /// is drawn smaller.</summary>
        internal static TouchControllerPad MadePad(int number)
        {
            var r = new Seeded(number);
            var pad = new TouchControllerPad { Name = "Pad " + number };
            int shape = r.Int(10);
            if (shape > 0)
            {
                pad.Aspect = Math.Round(0.3 + r.Next() * 3.2, 4);
                if (shape > 6) pad.Aspect2 = Math.Round(pad.Aspect >= 1 ? 0.3 + r.Next() * 0.65 : 1.05 + r.Next() * 2.4, 4);
            }
            int count = 1 + r.Int(20);
            bool packed = r.Int(4) == 0;
            for (int i = 0; i < count; i++)
            {
                double w = packed ? 0.05 + r.Next() * 0.3 : 0.03 + r.Next() * 0.25;
                double h = packed ? 0.05 + r.Next() * 0.3 : 0.03 + r.Next() * 0.25;
                var wd = new TouchControllerControl
                {
                    Kind = Kinds[r.Int(Kinds.Length)],
                    X = r.Next() * (1 - w), Y = r.Next() * (1 - h), W = w, H = h,
                    Code = r.Int(19),
                    Label = r.Int(3) == 0 ? "L" + i : "",
                };
                if (pad.Aspect2 > 0 && r.Int(5) > 0)
                {
                    double w2 = 0.03 + r.Next() * 0.3, h2 = 0.03 + r.Next() * 0.3;
                    wd.HasSecond = true;
                    wd.X2 = r.Next() * (1 - w2); wd.Y2 = r.Next() * (1 - h2); wd.W2 = w2; wd.H2 = h2;
                }
                pad.Controls.Add(wd);
            }
            return TouchControllerPadRules.Clean(pad);
        }

        private static TouchControllerPad Starter(TouchControllerStarter starter) => TouchControllerPadRules.Clean(TouchControllerStarters.Make(starter, "S"));

        private static IEnumerable<(string Name, TouchControllerPad Pad)> Pads(int made)
        {
            foreach (var s in TouchPlayTests.Starters) yield return (s.ToString(), Starter(s));
            for (int n = 1; n <= made; n++) yield return ("made pad " + n, MadePad(n));
        }

        // ── The rules, written out from the issue's table ──

        /// <summary>The board of a screen of that shape: the shorter side is
        /// 100 units.</summary>
        private static (double W, double H) BoardOf(double aspect) => aspect >= 1 ? (100 * aspect, 100) : (100, 100 / aspect);

        /// <summary>Each control's box in units on the board of the
        /// arrangement drawn: its shares times the board, kept on the board,
        /// and a stick and a D-pad made square at the middle of their box.</summary>
        private static PadRect[] UnitsOf(FitPad fit, int face, (double W, double H) b)
        {
            var units = new PadRect[fit.Controls.Count];
            for (int i = 0; i < units.Length; i++)
            {
                var a = fit.Controls[i].At[face].Value;
                double w = Math.Clamp(a.W, 0, 1) * b.W, h = Math.Clamp(a.H, 0, 1) * b.H;
                double x = Math.Clamp(a.X, 0, 1) * b.W, y = Math.Clamp(a.Y, 0, 1) * b.H;
                if (fit.Controls[i].Kind is "stick" or "dpad")
                {
                    double side = Math.Min(w, h);
                    x += (w - side) / 2; y += (h - side) / 2; w = h = side;
                }
                units[i] = new PadRect(Math.Clamp(x, 0, b.W - w), Math.Clamp(y, 0, b.H - h), w, h);
            }
            return units;
        }

        private static double Gap(double aFrom, double aSize, double bFrom, double bSize)
            => Math.Max(aFrom, bFrom) - Math.Min(aFrom + aSize, bFrom + bSize);

        /// <summary>Groups: controls no farther apart than 5 units along and
        /// down sit together, and so do the ones they sit with.</summary>
        private static int[] GroupsOf(PadRect[] u)
        {
            var group = Enumerable.Range(0, u.Length).ToArray();
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int i = 0; i < u.Length; i++)
                    for (int j = 0; j < u.Length; j++)
                        if (group[i] != group[j] && Gap(u[i].X, u[i].W, u[j].X, u[j].W) <= PadPlacement.Near
                            && Gap(u[i].Y, u[i].H, u[j].Y, u[j].H) <= PadPlacement.Near)
                        {
                            int from = Math.Max(group[i], group[j]), to = Math.Min(group[i], group[j]);
                            for (int k = 0; k < group.Length; k++) if (group[k] == from) group[k] = to;
                            merged = true;
                        }
            }
            return group;
        }

        /// <summary>Where each control is drawn at a scale, by its group's
        /// anchor: a group whose middle is more than 5% of the board left of
        /// the board's middle keeps its distance from the left edge, one more
        /// than 5% right of it from the right edge, the rest stay at the
        /// middle, and every one keeps its distance from the bottom.</summary>
        private static PadRect[] Anchored(PadRect[] u, int[] group, (double W, double H) b, double width, double height, double scale)
        {
            var rects = new PadRect[u.Length];
            for (int i = 0; i < u.Length; i++)
            {
                var mine = Enumerable.Range(0, u.Length).Where(k => group[k] == group[i]).ToList();
                double from = mine.Min(k => u[k].X), to = mine.Max(k => u[k].X + u[k].W);
                double off = (from + to) / 2 - b.W / 2;
                double x = off < -PadPlacement.Middle * b.W ? u[i].X * scale
                         : off > PadPlacement.Middle * b.W ? width - (b.W - u[i].X) * scale
                         : width / 2 + (u[i].X - b.W / 2) * scale;
                rects[i] = new PadRect(x, height - (b.H - u[i].Y) * scale, u[i].W * scale, u[i].H * scale);
            }
            return rects;
        }

        /// <summary>Nothing leaves the screen, and two groups keep at least
        /// 2 units between them along or down.</summary>
        private static bool Fits(PadRect[] rects, int[] group, double width, double height, double scale)
        {
            double slip = 0.01, room = PadPlacement.GapLeast * scale - slip;
            for (int i = 0; i < rects.Length; i++)
            {
                var r = rects[i];
                if (r.X < -slip || r.Y < -slip || r.Right > width + slip || r.Bottom > height + slip) return false;
                for (int j = i + 1; j < rects.Length; j++)
                    if (group[i] != group[j] && Gap(r.X, r.W, rects[j].X, rects[j].W) < room && Gap(r.Y, r.H, rects[j].Y, rects[j].H) < room)
                        return false;
            }
            return true;
        }

        private static bool Near(double a, double b, double scale) => Math.Abs(a - b) <= 1e-7 * Math.Max(1, scale) + 1e-9 * Math.Abs(b);

        private static bool SameRects(PadRect[] expected, PadRect[] actual, double scale)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                var e = expected[i];
                var a = actual[i];
                if (!(Near(e.X, a.X, scale) && Near(e.Y, a.Y, scale) && Near(e.W, a.W, scale) && Near(e.H, a.H, scale))) return false;
            }
            return true;
        }

        /// <summary>
        /// Every rule of the issue's table on one placement. The arrangement
        /// drawn is the screen's own when the pad has one for a screen held
        /// that way. Each control keeps its size in units of the shorter side.
        /// Its group is the groups rule's. Each group is anchored as the
        /// groups rule says, nothing leaves the screen and no two groups come
        /// closer than 2 units, and the pad is drawn smaller only when at its
        /// own size the groups would meet or one would leave the screen, and
        /// then at the largest size that fits.
        /// </summary>
        private static void HoldEveryRule(TouchControllerPad pad, double width, double height, double size, string what)
        {
            var fit = PadPlacement.Read(pad);
            var placed = PadPlacement.Place(fit, width, height, size);
            int way = width >= height ? PadPlacement.Sideways : PadPlacement.Upright;
            int face = fit.Faces[way] != 0 ? way : 1 - way;
            Assert.True(face == placed.Face, $"{what}: drew arrangement {placed.Face}, not {face}");
            Assert.True((face == way) == placed.Own, $"{what}: own");
            double natural = Math.Min(width, height) / PadPlacement.Short * (size > 0 ? size : 1);
            Assert.True(Near(natural, placed.Natural, natural), $"{what}: natural {placed.Natural}, not {natural}");

            var b = BoardOf(fit.Faces[face]);
            var u = UnitsOf(fit, face, b);
            var group = GroupsOf(u);
            for (int i = 0; i < u.Length; i++)
                for (int j = 0; j < u.Length; j++)
                    Assert.True((group[i] == group[j]) == (placed.Clusters[i] == placed.Clusters[j]), $"{what}: controls {i} and {j} grouped wrong");

            double s = placed.Scale;
            Assert.True(s > 0 && s <= natural * (1 + 1e-12), $"{what}: scale {s} of {natural}");
            for (int i = 0; i < u.Length; i++)
            {
                Assert.True(Near(u[i].W * s, placed.Rects[i].W, s) && Near(u[i].H * s, placed.Rects[i].H, s), $"{what}: control {i}'s size");
                Assert.True(Near(height - (b.H - u[i].Y) * s, placed.Rects[i].Y, s), $"{what}: control {i}'s distance from the bottom");
            }

            Assert.True(SameRects(Anchored(u, group, b, width, height, s), placed.Rects, s), $"{what}: a group not where its anchor puts it");
            Assert.True(Fits(placed.Rects, group, width, height, s), $"{what}: leaves the screen or two groups meet");
            if (s < natural * (1 - 1e-12))
            {
                Assert.False(Fits(Anchored(u, group, b, width, height, natural), group, width, height, natural), $"{what}: drawn smaller though it fits");
                double more = s * (1 + 1e-6);
                Assert.False(Fits(Anchored(u, group, b, width, height, more), group, width, height, more), $"{what}: not the largest that fits");
            }
        }

        [Fact]
        public void EveryRule_HoldsForTheStartersAndMadePads_OnEveryScreenBothWays()
        {
            int smaller = 0, placements = 0, sides = 0;
            foreach (var (name, pad) in Pads(300))
            {
                foreach (var (w, h) in BothWays())
                {
                    foreach (double size in name.StartsWith("made", StringComparison.Ordinal) ? new[] { 0.0 } : new[] { 0.0, 0.5, 1.5, 2.0 })
                    {
                        placements++;
                        HoldEveryRule(pad, w, h, size, $"{name} on {w}x{h} at size {size}");
                        var p = PadPlacement.Place(PadPlacement.Read(pad), w, h, size);
                        if (p.Scale < p.Natural * (1 - 1e-12)) smaller++;
                        if (p.Clusters.Distinct().Count() > 1) sides++;
                    }
                }
            }
            // The cases the rules speak of all came up.
            Assert.True(smaller > 100, $"{smaller} placements drawn smaller to fit");
            Assert.True(sides > 1000, $"{sides} placements of several groups");
            Assert.True(placements > 9000);
        }

        /// <summary>A stick and a D-pad stay square on every screen, a round
        /// button's box stays square to the four places its shares are kept
        /// to (the renderer draws its circle as wide as the box is short), and
        /// a control
        /// is the same share of the shorter side on screens of one shape and
        /// any size.</summary>
        [Fact]
        public void Sizes_KeepTheirShape_AgainstTheShorterSide()
        {
            foreach (var starter in TouchPlayTests.Starters)
            {
                var pad = Starter(starter);
                foreach (var (w, h) in BothWays())
                {
                    var p = PadPlacement.Place(PadPlacement.Read(pad), w, h);
                    for (int i = 0; i < pad.Controls.Count; i++)
                    {
                        if (pad.Controls[i].Kind is "stick" or "dpad") Assert.Equal(p.Rects[i].W, p.Rects[i].H, 9);
                        if (pad.Controls[i].Shape == TouchControllerControl.ShapeRound)
                            Assert.InRange(Math.Abs(p.Rects[i].W - p.Rects[i].H), 0, 1e-4 * Math.Max(w, h));
                    }
                }
                var small = PadPlacement.Place(PadPlacement.Read(pad), 1280, 720);
                var large = PadPlacement.Place(PadPlacement.Read(pad), 3840, 2160);
                for (int i = 0; i < pad.Controls.Count; i++)
                {
                    Assert.Equal(small.Rects[i].W / 720, large.Rects[i].W / 2160, 9);
                    Assert.Equal(small.Rects[i].X / 720, large.Rects[i].X / 2160, 9);
                    Assert.Equal((720 - small.Rects[i].Bottom) / 720, (2160 - large.Rects[i].Bottom) / 2160, 9);
                }
            }
        }

        /// <summary>The starters keep their controls off the left and right
        /// edges, where Windows takes edge swipes, by at least 8 units on
        /// every screen.</summary>
        [Fact]
        public void TheStarters_KeepOffTheSideEdges_OnEveryScreen()
        {
            foreach (var starter in TouchPlayTests.Starters)
            {
                var pad = Starter(starter);
                foreach (var (w, h) in BothWays())
                {
                    HoldEveryRule(pad, w, h, 0, $"{starter} on {w}x{h}");
                    var p = PadPlacement.Place(PadPlacement.Read(pad), w, h);
                    double edge = TouchControllerStarters.EdgeUnits * p.Scale - 1e-6;
                    foreach (var r in p.Rects)
                    {
                        Assert.True(r.X >= edge, $"{starter} on {w}x{h}: {r.X} from the left edge");
                        Assert.True(w - r.Right >= edge, $"{starter} on {w}x{h}: {w - r.Right} from the right edge");
                    }
                }
            }
        }

        /// <summary>A wider screen moves the left and right groups apart
        /// toward their edges and keeps the middle one at the middle: the
        /// full gamepad's sticks and buttons keep their distance from their
        /// edges, and Back, Guide and Start their place at the middle.</summary>
        [Fact]
        public void AWiderScreen_MovesTheSidesToTheirEdges_AndKeepsTheMiddle()
        {
            var pad = Starter(TouchControllerStarter.FullGamepad);
            var narrow = PadPlacement.Place(PadPlacement.Read(pad), 1920, 1080);
            var wide = PadPlacement.Place(PadPlacement.Read(pad), 2520, 1080);
            Assert.Equal(narrow.Scale, wide.Scale);
            int left = 0, right = 0, middle = 0;
            for (int i = 0; i < pad.Controls.Count; i++)
            {
                var a = narrow.Rects[i];
                var z = wide.Rects[i];
                Assert.Equal(a.Y, z.Y, 9);
                if (Math.Abs(a.X - z.X) < 1e-9) left++;
                else if (Math.Abs((1920 - a.Right) - (2520 - z.Right)) < 1e-9) right++;
                else
                {
                    Assert.Equal(a.X + a.W / 2 - 960, z.X + z.W / 2 - 1260, 9);
                    middle++;
                }
            }
            Assert.True(left > 0 && right > 0 && middle > 0, $"{left} left, {right} right, {middle} at the middle");
        }

        /// <summary>A pad keeps an arrangement for a screen held each way, and
        /// a screen uses its own. With only one, a screen held the other way
        /// draws it. The first edit there makes that screen's own, with the
        /// pad looking as it did, and Auto-fit gives it up again, so the pad
        /// is drawn from the other once more.</summary>
        [Fact]
        public void TheTwoArrangements_TheFirstEditHeldTheOtherWay_AndAutoFit()
        {
            foreach (var starter in TouchPlayTests.Starters)
            {
                var both = PadPlacement.Read(Starter(starter));
                Assert.True(both.Faces[0] > 1 && both.Faces[1] < 1);
                Assert.Equal((0, true), (PadPlacement.Place(both, 1920, 1080).Face, PadPlacement.Place(both, 1920, 1080).Own));
                Assert.Equal((1, true), (PadPlacement.Place(both, 1080, 1920).Face, PadPlacement.Place(both, 1080, 1920).Own));

                // Auto-fit on the upright screen leaves the sideways one alone.
                Assert.True(PadPlacement.AutoFit(both, 1080, 1920));
                Assert.Equal(0, both.Faces[1]);
                Assert.All(both.Controls, w => Assert.Null(w.At[1]));
                Assert.False(PadPlacement.AutoFit(both, 1080, 1920));
                Assert.False(PadPlacement.AutoFit(both, 1920, 1080));
                var borrowed = PadPlacement.Place(both, 1080, 1920);
                Assert.Equal((0, false), (borrowed.Face, borrowed.Own));

                // The first edit on the upright screen: it adopts what is
                // drawn there, so the pad looks the same and is now its own.
                PadPlacement.Adopt(both, borrowed.Rects, 1080, 1920);
                Assert.Equal(Math.Round(1080.0 / 1920, 9), Math.Round(both.Faces[1], 9));
                var adopted = PadPlacement.Place(both, 1080, 1920);
                Assert.Equal((1, true), (adopted.Face, adopted.Own));
                for (int i = 0; i < adopted.Rects.Length; i++)
                {
                    Assert.Equal(borrowed.Rects[i].X, adopted.Rects[i].X, 6);
                    Assert.Equal(borrowed.Rects[i].Y, adopted.Rects[i].Y, 6);
                    Assert.Equal(borrowed.Rects[i].W, adopted.Rects[i].W, 6);
                    Assert.Equal(borrowed.Rects[i].H, adopted.Rects[i].H, 6);
                }
                // Saved and read again, it keeps both.
                var kept = PadPlacement.Read(TouchControllerPadRules.Clean(PadPlacement.Write(both)));
                Assert.True(kept.Faces[0] > 1 && kept.Faces[1] < 1);

                // Auto-fit gives the upright one up, and the pad is drawn
                // from the sideways one again, as before the edit.
                Assert.True(PadPlacement.AutoFit(both, 1080, 1920));
                var again = PadPlacement.Place(both, 1080, 1920);
                Assert.Equal((0, false), (again.Face, again.Own));
                for (int i = 0; i < again.Rects.Length; i++) Assert.Equal(borrowed.Rects[i], again.Rects[i]);
            }
        }

        /// <summary>A control the second arrangement lacks is read at that
        /// board's middle, at its size in units, and a new control goes at
        /// the middle of the screen when it is free, else on the grid at the
        /// free place nearest it, 2 units from the others, with a place at
        /// the other board's middle.</summary>
        [Fact]
        public void AControlWithoutAPlace_GoesToTheMiddle()
        {
            var pad = new TouchControllerPad { Name = "Half", Aspect = 16.0 / 9, Aspect2 = 9.0 / 16 };
            pad.Controls.Add(new TouchControllerControl { Kind = "button", X = 0.1, Y = 0.1, W = 0.09, H = 0.16 });
            var fit = PadPlacement.Read(TouchControllerPadRules.Clean(pad));
            var second = fit.Controls[0].At[1].Value;
            var b = BoardOf(9.0 / 16);
            Assert.Equal(16, second.W * b.W, 1);
            Assert.Equal(16, second.H * b.H, 1);
            Assert.Equal(0.5, second.X + second.W / 2, 9);
            Assert.Equal(0.5, second.Y + second.H / 2, 9);

            var made = PadPlacement.Read(TouchControllerPadRules.Clean(new TouchControllerPad { Name = "Empty", Aspect = 16.0 / 9 }));
            int before = made.Controls.Count;
            var first = PadPlacement.Add(made, "button", 2, "", 1280, 720);
            var middle = first.At[0].Value;
            Assert.Equal(0.5, middle.X + middle.W / 2, 9);
            Assert.Equal(0.5, middle.Y + middle.H / 2, 9);
            Assert.Equal(PadPlacement.SizeOf("button").W * 7.2 / 1280, middle.W, 9);
            var next = PadPlacement.Add(made, "button", 3, "", 1280, 720).At[0].Value;
            double room = PadPlacement.GapLeast * 7.2;
            Assert.True(Gap(next.X * 1280, next.W * 1280, middle.X * 1280, middle.W * 1280) >= room - 1e-6
                || Gap(next.Y * 720, next.H * 720, middle.Y * 720, middle.H * 720) >= room - 1e-6);
            Assert.Equal(before + 2, made.Controls.Count);
        }

        /// <summary>The four starters' rectangles on three named screens:
        /// a 7-inch handheld's 1280 by 800, 1080 by 1920 held upright, and a square 1000 by 1000 where the sideways
        /// arrangement is drawn smaller, as PadPlacement gives them, to the
        /// thousandth of a pixel.</summary>
        [Fact]
        public void TheStartersRectangles_AreThePinnedOnes()
        {
            foreach (var starter in TouchPlayTests.Starters)
            {
                var pad = PadPlacement.Read(Starter(starter));
                foreach (var (w, h) in new[] { (1280, 800), (1080, 1920), (1000, 1000) })
                {
                    var (scale, numbers) = Pinned[$"{starter} {w}x{h}"];
                    var p = PadPlacement.Place(pad, w, h);
                    var pinned = numbers.Split(' ').Select(t => double.Parse(t, CultureInfo.InvariantCulture)).ToArray();
                    Assert.Equal(pinned.Length, p.Rects.Length * 4);
                    Assert.True(Math.Abs(scale - p.Scale) < 0.0006, $"{starter} {w}x{h}: scale {p.Scale}");
                    for (int i = 0; i < p.Rects.Length; i++)
                    {
                        var r = p.Rects[i];
                        var at = new[] { r.X, r.Y, r.W, r.H };
                        for (int k = 0; k < 4; k++)
                            Assert.True(Math.Abs(pinned[i * 4 + k] - at[k]) < 0.0006, $"{starter} {w}x{h} control {i}: {at[k]} for {pinned[i * 4 + k]}");
                    }
                }
            }
        }

        // X, Y, width and height of each control, in pixels, in the pad's
        // order, and the scale, from PadPlacement at the start of this lane.
        private static readonly Dictionary<string, (double Scale, string Rects)> Pinned = new()
        {
            ["FullGamepad 1280x800"] = (8, "79.93 48 96.001 240 208.074 96 192.002 80 1103.927 48 96.001 240 880.066 96 192.002 80 527.927 80 96.001 72 655.929 80 96.001 72 600.035 184 79.93 80 79.931 448 256 256 224.003 336 79.93 80 384.042 512 208 208 973.792 400 103.966 104 869.826 504 103.966 104 1077.757 504 103.966 104 973.792 608 103.966 104 641.736 544 208 208 689.77 432 79.93 80"),
            ["FullGamepad 1080x1920"] = (10.8, "86.4 669.696 108 280.896 216 669.696 216 97.152 885.6 669.696 108 280.896 648 669.696 216 97.152 399.6 864 129.6 86.4 550.8 864 129.6 86.4 486 971.904 108 107.904 86.4 1447.344 324 324 432 1360.896 97.2 97.152 86.4 1123.248 280.8 280.8 750.6 1339.2 118.8 118.848 631.8 1458.048 118.8 118.848 869.4 1458.048 118.8 118.848 750.6 1576.704 118.8 118.848 669.6 1036.8 259.2 259.2 540 1209.6 86.4 86.4"),
            ["FullGamepad 1000x1000"] = (6.419, "64.134 396.611 77.029 192.571 166.954 435.125 154.059 64.19 858.722 396.611 77.029 192.571 679.101 435.125 154.059 64.19 410.075 422.287 77.029 57.771 512.781 422.287 77.029 57.771 467.933 505.734 64.134 64.19 64.135 717.563 205.409 205.409 179.735 627.696 64.134 64.19 308.147 768.915 166.895 166.895 754.305 679.048 83.42 83.447 670.885 762.496 83.42 83.447 837.725 762.496 83.42 83.447 754.305 845.943 83.42 83.447 487.87 794.591 166.895 166.895 526.412 704.724 64.134 64.19"),
            ["Racing 1280x800"] = (8, "79.932 384 320 320 79.93 80 208.074 88 991.996 80 208.074 88 911.924 320 128.002 384 1072.069 320 128.002 384 761.736 576 103.966 104 761.736 440 103.966 104 527.927 80 96.001 72 655.929 80 96.001 72"),
            ["Racing 1080x1920"] = (10.8, "86.4 1360.896 388.8 388.8 86.4 669.696 237.6 107.904 756 669.696 237.6 107.904 626.4 1231.104 151.2 518.4 820.8 1231.104 151.2 518.4 626.4 1058.304 129.6 129.6 799.2 1058.304 129.6 129.6 399.6 864 129.6 86.4 550.8 864 129.6 86.4"),
            ["Racing 1000x1000"] = (8.564, "85.563 554.693 342.544 342.544 85.561 229.276 222.732 94.2 691.707 229.276 222.732 94.2 605.993 486.184 137.019 411.053 777.42 486.184 137.019 411.053 445.224 760.219 111.29 111.327 445.224 614.638 111.29 111.327 380.032 229.276 102.764 77.072 517.051 229.276 102.764 77.072"),
            ["Handheld 1280x800"] = (8, "79.93 304 112.073 112 79.93 448 112.073 112 1087.998 304 112.073 112 1087.998 448 112.073 112 527.927 80 96.001 96 655.929 80 96.001 96 383.997 368 512.006 288"),
            ["Handheld 1080x1920"] = (10.8, "86.4 971.904 151.2 151.296 86.4 1166.4 151.2 151.296 842.4 971.904 151.2 151.296 842.4 1166.4 151.2 151.296 399.6 669.696 129.6 129.6 550.8 669.696 129.6 129.6 302.4 1382.4 475.2 324.096"),
            ["Handheld 1000x1000"] = (8.621, "86.132 465.513 120.769 120.691 86.132 620.687 120.769 120.691 793.099 465.513 120.769 120.691 793.099 620.687 120.769 120.691 379.231 224.132 103.45 103.449 517.165 224.132 103.45 103.449 224.132 534.479 551.735 310.347"),
            ["TouchArea 1280x800"] = (8, "255.995 176 768.01 496"),
            ["TouchArea 1080x1920"] = (10.8, "86.4 907.2 907.2 799.104"),
            ["TouchArea 1000x1000"] = (10, "19.994 220 960.012 620"),
        };
    }
}
